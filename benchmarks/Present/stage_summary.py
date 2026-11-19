"""拆解 PresentMon v1 同一行的时间点；分析 >40 ms 的显示间隔。阈值针对本仓库 20 ms/批的实验，不是 VSync。"""
import argparse
from bisect import bisect_left, bisect_right
import csv
import json
import math
from pathlib import Path

from summarize import displayed_chains, distribution, read_text


def metric(frame, name):
    try:
        value = float(frame.row[name])
    except (KeyError, ValueError, TypeError):
        return None
    return value if math.isfinite(value) else None


def ready_delay(frame):
    value = metric(frame, 'msUntilRenderComplete')
    # 保守口径：仅拆解明确落在 Present 和 Display 之间的 ready，未知/零/反序不冒充 0 ms。
    return value if value is not None and 0 < value <= frame.delay_ms else None


def stages(frames):
    values = {k: [] for k in ('presentToDisplay', 'presentToReady', 'readyToDisplay', 'gpuActive', 'inPresentApi')}
    longer_before_ready = 0
    for f in frames:
        values['presentToDisplay'].append(f.delay_ms)
        ready = ready_delay(f)
        if ready is not None:
            tail = f.delay_ms - ready  # 逐事件相减，不能用两列 P95 相减。
            values['presentToReady'].append(ready)
            values['readyToDisplay'].append(tail)
            longer_before_ready += ready > tail
        for key, col in [('gpuActive', 'msGPUActive'), ('inPresentApi', 'msInPresentAPI')]:
            v = metric(f, col)
            if v is not None and v >= 0:
                values[key].append(v)
    return {'frames': len(frames), 'readyUnavailable': len(frames)-len(values['presentToReady']),
            'moreTimeBeforeReadyThanAfter': longer_before_ready, 'ms': {k: distribution(v) for k, v in values.items()}}


def pointer_gap(report, prev, nxt):
    hz = report['stopwatchFrequency']
    def ms(ticks):
        return ticks * 1000 / hz
    info = {'atMs': ms(prev.display - report['measurement']['begin']),
            'displayGapMs': ms(nxt.display - prev.display), 'nextPresentAfterPreviousDisplayMs': ms(nxt.present - prev.display),
            'presentToReadyMs': ready_delay(nxt), 'presentToDisplayMs': nxt.delay_ms}
    if prev.display < nxt.present:
        for key in ('moveQpc', 'uiRecordQpc', 'requestQpc', 'renderBeginQpc'):
            if key not in report:  # 早期记录没有事件时间戳；缺失与事件数为零不是一回事。
                continue
            times = report[key]
            lo, hi = bisect_left(times, prev.display), bisect_left(times, nxt.present)
            edges = [prev.display, *times[lo:hi], nxt.present]
            info[key] = {'countBeforePresent': hi-lo, 'longestSilenceMs': ms(max(b-a for a,b in zip(edges, edges[1:])))}
    if 'requestQpc' in report and 'renderBeginQpc' in report:
        # 同一个 WaveformView，失效请求直到 Render 开始才重新放行。这是 UI 内的等待，不绑定到 ETW 那一帧。
        requests, begins = report['requestQpc'], report['renderBeginQpc']
        i = bisect_right(requests, prev.display) - 1
        if i >= 0:
            req = requests[i]
            j = bisect_left(begins, req)
            if j == len(begins) or begins[j] > prev.display:
                info['outstandingUiRequest'] = {'requestedBeforePreviousDisplayMs': ms(prev.display - req),
                    'requestToNextRenderBeginMs': ms(begins[j] - req) if j < len(begins) else None}
    return info


def diagnose(report, rows):
    hz = report['stopwatchFrequency']
    result = []
    for counts, shown in displayed_chains(report, rows):
        data = {**counts, 'all': stages(shown), 'presentToDisplayOver30Ms': stages([f for f in shown if f.delay_ms > 30])}
        # 未知记录也有可能显示过，此时不能把两条可见记录当作相邻画面。单帧分解仍然有效。
        if counts['unknown']:
            data['displayGapsOver40Ms'] = None
        else:
            late = [(a, b) for a, b in zip(shown, shown[1:]) if (b.display - a.display)*1000 > 40*hz]
            checkpoints = {}
            for ms in (20, 30, 40):
                state = dict(notPresented=0, submittedNotReady=0, readyNotDisplayed=0, unknownReady=0)
                for a, b in late:
                    # 在上一次 Display + ms 时，看下一次实际显示的那一帧（不是就近找 UI 帧）。
                    cutoff = a.display + round(ms * hz / 1000)
                    ready = ready_delay(b)
                    if cutoff < b.present:
                        key = 'notPresented'
                    elif ready is None:
                        key = 'unknownReady'
                    elif cutoff < b.present + round(ready * hz / 1000):
                        key = 'submittedNotReady'
                    else:
                        key = 'readyNotDisplayed'
                    state[key] += 1
                checkpoints[str(ms)] = state
            data['displayGapsOver40Ms'] = {'count': len(late), 'intervals': max(0, len(shown)-1),
                'checkpointMsAfterPreviousDisplay': checkpoints, 'nextDisplayedFrame': stages([b for _, b in late])}
            if 'measurement' in report:
                data['displayGapsOver40Ms']['pointerExamples'] = [pointer_gap(report, a, b) for a, b in late]
        result.append(data)
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path); parser.add_argument('csv', type=Path)
    args = parser.parse_args()
    with read_text(args.report) as report, read_text(args.csv) as events:
        print(json.dumps(diagnose(json.load(report), csv.DictReader(events)), indent=2))
