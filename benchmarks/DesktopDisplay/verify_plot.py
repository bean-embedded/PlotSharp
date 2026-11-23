"""Recompute full PlotView interaction and desktop latency bounds from a captured run."""
import argparse
import csv
import json
from bisect import bisect_left
from pathlib import Path

from analyze import decode_recorder_log, first_visible_sample, p95, report, trace_complete


def earliest_display(views, submissions, data):
    # 批次进入曲线层以前发起的 Present 不可能包含它。在所有较晚提交中取最早的显示时间。
    # 合成器可能继续提交旧帧，因此这给出乐观下界。未知显示时间回退到提交时刻。
    submissions = sorted(submissions)
    starts = [start for start, _ in submissions]
    suffix = [display for _, display in submissions]
    for i in range(len(suffix) - 2, -1, -1):
        suffix[i] = min(suffix[i], suffix[i + 1])
    results = []
    next_batch = data['warmup'] + 1
    for view in views:
        batch, tick = view['id'], view['qpc']
        if batch < next_batch:
            continue
        i = bisect_left(starts, tick)
        lower = suffix[i] if i < len(suffix) else tick
        for n in range(next_batch, batch + 1):
            if (n - 1) * data['rate'] // data['hz'] < first_visible_sample(data, batch):
                raise ValueError('A batch expired before it reached the curve layer')
            if tick < data['ready'][n]:
                raise ValueError('View preceded acquisition')
            results.append((lower - data['ready'][n]) * 1000 / data['frequency'])
        next_batch = batch + 1
    if len(results) != data['frames']:
        raise ValueError('Incomplete steady window')
    return p95(results)


def verify(directory):
    data = json.loads((directory / 'batches.json').read_text())
    info = json.loads((directory / 'interaction.json').read_text())
    pos = json.loads((directory / 'positions.json').read_text())
    views = info['views']
    last = len(data['ready']) - 1
    if (data['transport'] != 'plot-columns-full' or not info['ShowGrid'] or not info['IsSampleCursorEnabled'] or
            info['hostMarkers'] != 2 or views[0]['id'] != 0 or views[-1]['id'] != last or
            info['acceptedPerChannel'] != data['capacity'] + last * data['rate'] // data['hz'] or
            info['retainedPerChannel'] != data['capacity'] or
            any(a['id'] >= b['id'] or a['qpc'] >= b['qpc'] for a, b in zip(views, views[1:]))):
        raise ValueError('Invalid scene, producer or cache sequence')
    rebuilt = 0
    previous_end = 0
    for view in views:
        end = data['capacity'] + view['id'] * data['rate'] // data['hz']
        right = (end - 1) * data['width'] // data['capacity'] + 1
        rebuilt += min(data['width'], right - previous_end * data['width'] // data['capacity'])
        previous_end = end
    if rebuilt != info['ColumnsRebuilt']:
        raise ValueError('Unexpected dirty column count')
    analysis = report(directory)
    if not trace_complete(decode_recorder_log((directory / 'chart.log').read_bytes())):
        raise ValueError('Incomplete ETW trace')
    candidates = []
    with (directory / 'present.csv').open(encoding='utf-8-sig', newline='') as f:
        for row in csv.DictReader(f):
            if int(row['ProcessID']) != pos['pid'] or row['Dropped'] == '1':
                continue
            start = int(row['QPCTime'])
            if row['SwapChainAddress'] != analysis['present']['swapChain']:
                continue
            ms = float(row['msUntilDisplayed'] or '0') if row['Dropped'] == '0' else 0
            candidates.append((start, start + max(0, int(ms * data['frequency'] / 1000))))
    if not candidates:
        raise ValueError('No display events')
    begin, finish = data['ready'][data['warmup'] + 1], data['ready'][-1]
    def gaps(stamps):
        # 包含首尾静默时间，避免只统计指针偶尔有响应的片段。
        edges = [begin, *stamps, finish]
        if any(b < a for a, b in zip(edges, edges[1:])):
            raise ValueError('Input stamps outside steady state')
        return [(b - a) * 1000 / data['frequency'] for a, b in zip(edges, edges[1:])]
    moves, reads = info['moveQpc'], info['readQpc']
    sweeping = info['scenario'] == 'sweep'
    if info['scenario'] not in ('idle', 'sweep') or (sweeping and (not reads or max(gaps(moves)) > 1000)) or (not sweeping and moves):
        raise ValueError('Pointer activity differs from the selected workload')
    cursor_gap = p95(gaps(reads)) if reads else None
    failures = list(analysis['failures'])
    if sweeping and info.get('pointerInput') == 'routed':
        if info['exits']:
            raise ValueError('The injected pointer left the plot while sweeping')
        if cursor_gap is None or cursor_gap > 3 * 1000 / data['hz']:
            failures.append('Four-channel readout P95 gap exceeds three refresh periods')
    scene_ages = []
    next_batch = data['warmup'] + 1
    for view in views:
        for batch in range(next_batch, view['id'] + 1):
            scene_ages.append((view['qpc'] - data['ready'][batch]) * 1000 / data['frequency'])
        next_batch = max(next_batch, view['id'] + 1)
    return dict(scenario=info['scenario'], pointerInput=info.get('pointerInput', 'native-message'),
                readyToSceneP95Ms=p95(scene_ages), earliestPossibleVisibleP95Ms=earliest_display(views, candidates, data),
                desktopCoveredP95Ms=analysis['readyToCoveredP95Ms'], distinct=analysis['distinctObserved'],
                covered=data['frames'] - analysis['notCovered'], invalid=analysis['invalidColourReads'],
                uiP95Ms=analysis['uiRecordP95Ms'], missed=analysis['present']['missedVblanks'], slots=analysis['present']['refreshSlots'],
                missedPercent=analysis['present']['missedPercent'], modes=analysis['present']['displayedModes'],
                moves=len(moves), reads=len(reads), readGapP95Ms=cursor_gap,
                rebuilt=rebuilt, advanced=len(views)-1, passed=not failures, failures=failures)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    print(json.dumps(verify(parser.parse_args().directory), indent=2))
