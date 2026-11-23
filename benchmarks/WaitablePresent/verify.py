"""Validate swap-chain wait order, sample accounting, and bracketed batch-to-display correlation."""
import argparse
import csv
import json
import sys
from bisect import bisect_right
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'DesktopDisplay'))
from analyze import first_visible_sample, p95, report
from cursor_stats import cursor_stats


def match_present(starts, frames, timestamp):
    # ETW 的 Present 入口必须位于同一个原生调用的前后 QPC 之间。
    i = bisect_right(starts, timestamp) - 1
    if i < 0 or timestamp > frames[i]['presentEnd']:
        raise ValueError(f'No Present bracket contains QPC {timestamp}')
    return i


def column_stats(data, frames):
    width, capacity = data['width'], data['capacity']
    previous_end = 0
    histogram = Counter()
    for frame in frames:
        end = capacity + frame['id'] * data['rate'] // data['hz']
        right = (end - 1) * width // capacity + 1
        rebuilt = min(width, right - previous_end * width // capacity)
        copied = rebuilt if data['transport'] == 'columns-scroll' else width
        shift = right - ((previous_end - 1) * width // capacity + 1) if copied < width else 0
        expected = (shift, rebuilt, copied, 0)
        if tuple(frame[k] for k in ('shift', 'rebuilt', 'copied', 'hr')) != expected:
            raise ValueError(f'Incorrect column submission at batch {frame["id"]}: expected {expected}')
        previous_end = end
        if frame['id'] > data['warmup']:
            histogram[copied] += 1
    return dict(copiedColumnsHistogram=dict(sorted(histogram.items())))


def verify(directory):
    result = report(directory)
    data = json.loads((directory / 'batches.json').read_text())
    frames = json.loads((directory / 'frames.json').read_text())
    pos = json.loads((directory / 'positions.json').read_text())
    ready, freq = data['ready'], data['frequency']
    last = len(ready) - 1
    if (data['acceptedPerChannel'] != data['capacity'] + last * data['rate'] // data['hz']
            or data['retainedPerChannel'] != data['capacity'] or frames[0]['id'] != 0 or frames[-1]['id'] != last):
        raise ValueError('Incomplete producer or viewport sequence')
    draw = ['snapshot', 'drawn', 'uploaded']
    wait = ['waitBegin', 'slot']
    order = data['order']
    phases = {'wait-first': wait + draw, 'snapshot-first': draw + wait}[order] + ['presentBegin', 'presentEnd']
    for i, f in enumerate(frames):
        stamps = [f[k] for k in phases]
        if (stamps != sorted(stamps) or (i and (f['id'] <= frames[i-1]['id'] or stamps[0] < frames[i-1]['presentEnd']))
                or ready[f['id']] > f['snapshot']):
            raise ValueError('Invalid wait, batch or submission timeline')

    starts = [r['presentBegin'] for r in frames]
    seen, displayed = set(), []
    chain = result['present']['swapChain']
    with (directory / 'present.csv').open(encoding='utf-8-sig', newline='') as f:
        for row in csv.DictReader(f):
            if int(row['ProcessID']) != pos['pid'] or row['SwapChainAddress'] != chain:
                continue
            qpc = int(row['QPCTime'])
            i = match_present(starts, frames, qpc)
            if i in seen:
                raise ValueError('Two ETW rows for one submission')
            seen.add(i)
            if row['Dropped'] == '0' and float(row['msUntilDisplayed']) > 0:
                displayed.append((frames[i]['id'], qpc + round(float(row['msUntilDisplayed']) * freq / 1000)))
    first = data['warmup'] + 1
    steady = {i for i, r in enumerate(frames) if ready[first] <= r['presentBegin'] <= ready[last]}
    if not steady or steady - seen:
        raise ValueError('Missing steady-state submissions in ETW')
    # 上屏时刻按 QPC 排序。上屏后的窗口包含被合并的批次时，才取该时刻作其延迟上界。
    next_id = first
    covered, identical = [], []
    for batch, stamp in sorted(displayed, key=lambda item: item[1]):
        if batch < first:
            continue
        identical.append((stamp - ready[batch]) * 1000 / freq)
        window_start = first_visible_sample(data, batch)
        for n in range(next_id, batch + 1):
            if (n-1) * data['rate'] // data['hz'] >= window_start:
                covered.append((stamp-ready[n]) * 1000 / freq)
        next_id = max(next_id, batch + 1)
    active = [r for r in frames if r['id'] >= first]
    extras = {}
    if data.get('transport') in ('columns-full', 'columns-scroll'):
        extras = column_stats(data, frames)
        display_by_id = dict(displayed)
        # 对确实读到同一批号的帧，比较系统显示时间和像素读回完成时间。
        # 这个差值包含观察器采样间隔，只作诊断，不用于替代桌面验收。
        reads = {}
        with (directory / 'desktop.csv').open(newline='') as f:
            for row in csv.DictReader(f):
                batch = int(row['id'])
                if batch >= first and batch in display_by_id:
                    reads.setdefault(batch, int(row['qpc']))
        extras.update(pairedDesktopReads=len(reads), displayToFirstReadP95Ms=p95([
            (stamp - display_by_id[batch]) * 1000 / freq for batch, stamp in reads.items()]))
    cursor_path = directory / 'cursor.json'
    if cursor_path.is_file() or data.get('pointerMode', 'off') != 'off':
        cursor = json.loads(cursor_path.read_text())
        if cursor['scenario'] != data.get('pointerMode', cursor['scenario']):
            raise ValueError('Pointer mode does not match the recorded workload')
        extras.update(cursor_stats(data, frames, displayed, cursor))
        if extras['pointerMode'] == 'sweep' and extras['pointerDisplayedGapP95Ms'] > 3 * 1000 / data['hz']:
            result['failures'].append('Displayed cursor P95 gap exceeds three refresh periods')
            result['passed'] = False
    return dict(order=order, transport=data.get('transport', 'bitmap'), maxLatency=data.get('maxLatency', 1), interval=data.get('interval', 1),
                acceptedPerChannel=data['acceptedPerChannel'], retainedPerChannel=data['retainedPerChannel'],
                waitP95Ms=p95([(r['slot']-r['waitBegin'])*1000/freq for r in active]),
                sampleAgeAtReadP95Ms=p95([(r['snapshot']-ready[r['id']])*1000/freq for r in active]),
                batchAgeAtPresentP95Ms=p95([(r['presentBegin']-ready[r['id']])*1000/freq for r in active]),
                presentToDisplayP95Ms=result['present']['stages']['ms']['presentToDisplay']['p95'],
                drawP95Ms=result['uiRecordP95Ms'], steadyPresentBrackets=len(steady), etwCovered=len(covered),
                etwReadyToCoveredP95Ms=p95(covered), etwReadyToIdenticalP95Ms=p95(identical),
                desktopCoveragePercent=100-result['unobservedPercent'], desktopReadyToCoveredP95Ms=result['readyToCoveredP95Ms'],
                missedPercent=result['present']['missedPercent'], missedSlots=result['present']['missedVblanks'],
                slots=result['present']['refreshSlots'], modes=result['present']['displayedModes'], passed=result['passed'],
                failures=result['failures']) | extras


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    print(json.dumps(verify(parser.parse_args().directory), indent=2))
