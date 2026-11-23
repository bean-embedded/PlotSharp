"""Validate swap-chain wait order, sample accounting, and bracketed batch-to-display correlation."""
import argparse
import csv
import json
import sys
from bisect import bisect_right
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'DesktopDisplay'))
from analyze import p95, report


def match_present(starts, frames, timestamp):
    # ETW 的 Present 入口必须位于同一个原生调用的前后 QPC 之间。
    i = bisect_right(starts, timestamp) - 1
    if i < 0 or timestamp > frames[i]['presentEnd']:
        raise ValueError(f'No Present bracket contains QPC {timestamp}')
    return i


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
        window_start = batch * data['rate'] // data['hz'] - data['capacity']
        for n in range(next_id, batch + 1):
            if (n-1) * data['rate'] // data['hz'] >= window_start:
                covered.append((stamp-ready[n]) * 1000 / freq)
        next_id = max(next_id, batch + 1)
    active = [r for r in frames if r['id'] >= first]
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
                failures=result['failures'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    print(json.dumps(verify(parser.parse_args().directory), indent=2))
