"""分析放大扫动中每个可配对的失效请求；不把最近的 Present 认作该次 Render 的结果。"""
import argparse
from bisect import bisect_left
from collections import Counter
import json
from pathlib import Path

from summarize import distribution, read_text


def analyze(report, threshold_ms=30):
    begin, end = (report['measurement'][k] for k in ('begin', 'finish'))
    hz = report['stopwatchFrequency']

    def ms(ticks):
        return 1000 * ticks / hz

    def window(key):
        return sorted(t for t in report[key] if begin <= t <= end)

    requests, renders, moves = map(window, ('requestQpc', 'renderBeginQpc', 'moveQpc'))
    probe = report.get('composition')
    states = {s['requestQpc']: s for s in probe['requests']} if probe else {}
    batches = {b['id']: b for b in probe['batches']} if probe else {}
    # 官方仪表只给时长；用同步回调的结束 QPC 倒推起点。因此交叠是估计值，不是 CPU 活跃时间。
    spans = [(p['endQpc'] - round(p['durationMs'] * hz / 1000), p)
             for p in probe['renderPasses']] if probe else []
    intervals, slow = [], []
    unpaired = ambiguous = 0
    targets = [bisect_left(renders, q) for q in requests]
    counts = Counter(targets)
    for q, j in zip(requests, targets):
        if j == len(renders):
            unpaired += 1  # 测量窗口在下一次 Render 前结束。
            continue
        r = renders[j]
        if counts[j] != 1:
            ambiguous += 1  # 多个请求共用一个 Render，不重复认领区间。
            continue
        wait = ms(r-q)
        intervals.append(wait)
        if wait <= threshold_ms:
            continue
        item = {'atMs': ms(q-begin), 'waitMs': wait, 'moves': bisect_left(moves, r) - bisect_left(moves, q)}
        if probe:
            state = states.get(q, {})
            b = batches.get(state.get('batchId'), {})
            processed = b.get('processedObservedQpc')
            # 这是再前一个“观测到的批”，不是通过与 Present 邻近配出的显示帧。
            earlier = batches.get(b['id']-1, {}) if b else {}
            earlier_end = earlier.get('renderedObservedQpc')
            item.update(earlierBatchRenderedRelativeToRequestMs=None if earlier_end is None else ms(earlier_end-q),
                        batchId=b.get('id'), processedAtRequest=state.get('processed'),
                        renderedAtRequest=state.get('rendered'), requestToProcessedObservedMs=None,
                        processedObservedToRenderMs=None, longestRenderPassOverlapMs=None)
            # 只拆解观测到先后关系的 pending 请求；已经完成、观测缺失或回调晚到都不能硬拆。
            if state.get('processed') is False and processed is not None and q <= processed <= r:
                item.update(requestToProcessedObservedMs=ms(processed-q), processedObservedToRenderMs=ms(r-processed))
            if spans:
                overlap, p = max(((max(0, min(r, p['endQpc'])-max(q, a)), p) for a, p in spans), key=lambda x: x[0])
                item['longestRenderPassOverlapMs'] = ms(overlap)
                if overlap and p.get('cpu') is not None:
                    cpu = p['cpu']
                    # 计数器覆盖整个 Update 结束→绘制计时结束，不按交集比例分摊 CPU，也不用周期推算时长。
                    item['overlappingPass'] = {'drawWallMs': p['durationMs'], 'bracketWallMs': ms(p['endQpc']-cpu['updateEndQpc']),
                                               'threadCpuMs': cpu['cpu100ns']/10000, 'cycles': cpu['cycles']}
        slow.append(item)
    return {'requests': len(requests), 'unpairedAtEnd': unpaired, 'ambiguousRequests': ambiguous,
            'requestToRenderMs': distribution(intervals), 'thresholdMs': threshold_ms, 'slow': slow}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path)
    parser.add_argument('--threshold-ms', type=float, default=30)
    args = parser.parse_args()
    with read_text(args.report) as f:
        print(json.dumps(analyze(json.load(f), args.threshold_ms), indent=2))
