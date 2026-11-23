"""Correlate batch IDs read from the Windows desktop with the producer's QPC clock."""
import argparse
import codecs
import csv
import json
import math
import re
from collections import Counter
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Present'))
from summarize import displayed_chains, distribution
from stage_summary import ready_delay, stages


def p95(values):
    return sorted(values)[math.ceil(.95 * len(values)) - 1] if values else None


def first_visible_sample(data, batch):
    """Earliest plotted sample, relative to the end of the prefill."""
    end = batch * data['rate'] // data['hz']
    capacity = data.get('capacity', 10 * data['rate'])
    if data.get('transport') in ('columns-full', 'columns-scroll', 'plot-columns-full', 'plot-cache'):
        # 固定时间格只显示最后 width 列，可能比原始环形缓冲少不到一列。
        width = data['width']
        left = (end + capacity - 1) * width // capacity + 1 - width
        return (left * capacity + width - 1) // width - capacity
    return end - capacity


def analyze(data, rows, method):
    ready = data['ready']
    warmup = data['warmup']
    first, last = warmup + 1, len(ready) - 1
    if last - warmup != data['frames'] or any(a >= b for a, b in zip(ready[1:], ready[2:])):
        raise ValueError('Expected strictly ordered producer timestamps and a complete run')
    ms = 1000 / data['frequency']
    period = 1000 / data['hz']
    first_seen = {}
    invalid = 0
    read_times = []
    previous_stamp = -1
    previous_desktop = 0
    duplicate_calibrated = False
    for row in rows:
        stamp, batch = int(row['qpc']), int(row['id'])
        if stamp <= previous_stamp:
            raise ValueError('Desktop observations must be in QPC order')
        previous_stamp = stamp
        if method == 'dxgi-duplication':
            desktop = int(row['desktopQpc'])
            if not previous_desktop < desktop <= stamp or int(row['accumulated']) < 1:
                raise ValueError('Invalid desktop duplication timestamps or frame count')
            if 1 <= batch <= last and desktop < ready[batch]:
                raise ValueError('Desktop image preceded its batch')
            previous_desktop = desktop
            duplicate_calibrated |= batch == 0 and stamp < ready[first]
        # 尾批可能在生产结束后才到桌面。窗口从第一批就绪起，一直验证到尾批出现。
        if stamp >= ready[first] and last not in first_seen:
            invalid += not (0 <= batch <= last)
        if ready[first] <= stamp <= ready[last]:
            read_times.append(stamp)
        if first <= batch <= last:
            if stamp < ready[batch]:
                raise ValueError('Colour appeared before batch was ready')
            if first_seen and batch < next(reversed(first_seen)):
                raise ValueError('Out-of-order colour')
            first_seen.setdefault(batch, stamp)
    if not first_seen:
        raise ValueError('No measured batch observed')
    # 只有后继窗口仍保留整批样本时，才能给出首次覆盖延迟的上界。
    covered_latency = []
    cumulative = first
    for batch, stamp in first_seen.items():
        first_in_window = first_visible_sample(data, batch)
        covered_latency.extend((stamp - ready[n]) * ms for n in range(cumulative, batch + 1)
                               if (n - 1) * data['rate'] // data['hz'] >= first_in_window)
        cumulative = batch + 1
    observed_times = list(first_seen.values())
    intervals = [(b - a) * ms for a, b in zip(observed_times, observed_times[1:])]
    renders = [v['ms'] for v in data['render'] if ready[first] <= v['qpc'] <= ready[last]]
    if any(not math.isfinite(v) or v <= 0 for v in renders):
        raise ValueError('Invalid UI render duration')
    missing = data['frames'] - len(first_seen)
    return dict(method=method, duplicationCalibrated=duplicate_calibrated, expected=data['frames'], distinctObserved=len(first_seen),
                distinctHz=len(first_seen) / (data['frames'] / data['hz']),
                unobserved=missing, unobservedPercent=100 * missing / data['frames'],
                notCovered=data['frames'] - len(covered_latency), invalidColourReads=invalid,
                readIntervalP95Ms=p95([(b - a) * ms for a, b in zip(read_times, read_times[1:])]),
                observedWaveIntervalP95Ms=p95(intervals), intervalsOver1p5Periods=sum(t > 1.5 * period for t in intervals),
                readyToCoveredP95Ms=p95(covered_latency),
                readyToIdenticalP95Ms=p95([(t - ready[n]) * ms for n, t in first_seen.items()]),
                uiRecordP95Ms=p95(renders), uiRecords=len(renders))


def missed_slot_stages(shown, slots, frequency, panel_hz):
    # 每个长间隔可能覆盖多个刷新周期。仅用下一张实际显示帧自己的 Present/Ready 时间戳。
    counts = dict(notPresented=0, submittedNotReady=0, readyNotDisplayed=0, unknownReady=0)
    lead_ms = []
    for previous, following, span in zip(shown, shown[1:], slots):
        if span < 2:
            continue
        delay = ready_delay(following)
        ready = None if delay is None else following.present + round(delay * frequency / 1000)
        for j in range(1, span):
            checkpoint = previous.display + round(j * frequency / panel_hz)
            if checkpoint < following.present:
                counts['notPresented'] += 1
            elif ready is None:
                counts['unknownReady'] += 1
            elif checkpoint < ready:
                counts['submittedNotReady'] += 1
            else:
                counts['readyNotDisplayed'] += 1
                lead_ms.append((checkpoint - ready) * 1000 / frequency)
    return {'checkpoints': counts, 'alreadyReadyLeadMs': distribution(lead_ms)}


def present_stats(directory, data, pid, panel_hz):
    first = data['ready'][data['warmup'] + 1]
    last = data['ready'][-1]
    timing = {'measurement': {'begin': first, 'finish': last},
              'stopwatchFrequency': data['frequency'], 'processId': pid}
    with (directory / 'present.csv').open(encoding='utf-8-sig', newline='') as f:
        rows = csv.DictReader(f, strict=True)
        def complete_rows():
            for row in rows:
                if None in row or None in row.values() or not row['QPCTime']:
                    raise ValueError('Truncated PresentMon CSV')
                yield row
        chains = list(displayed_chains(timing, complete_rows()))
    if len(chains) != 1:
        raise ValueError('Expected one chart swap chain')
    counts, shown = chains[0]
    ms = 1000 / data['frequency']
    intervals = [(b.display - a.display) * ms for a, b in zip(shown, shown[1:])]
    result = counts | {'displayIntervalP95Ms': p95(intervals)}
    result['displayedModes'] = dict(Counter(frame.row['PresentMode'] for frame in shown))
    result['stages'] = stages(shown)
    if panel_hz == data['hz'] and intervals:
        # 计入稳态首尾，避免仅截到一小段连续帧也给出 0% 漏刷新。
        slots = [max(0, math.floor(gap * panel_hz / 1000 + .5)) for gap in intervals]
        edges = sum(math.floor(gap * panel_hz / data['frequency'])
                    for gap in [shown[0].display - first, last - shown[-1].display])
        result['edgeSlots'] = edges
        result['intervalSlotHistogram'] = dict(sorted(Counter(slots).items()))
        # 稳态两端和未知显示事件没有可归属的相邻帧，不作阶段判断。
        if not counts['unknown']:
            result['interiorMisses'] = missed_slot_stages(shown, slots, data['frequency'], panel_hz)
        missed = edges + sum(max(0, slot - 1) for slot in slots)
        total = edges + sum(slots)
        if total:
            result.update(missedVblanks=missed, refreshSlots=total, missedPercent=100 * missed / total)
    return result


def trace_complete(log):
    return 'Stopped recording.' in log and not re.search(r'(?im)^.*(?:[1-9]\d* ETW events were lost|\berror:)', log)


def acceptance(data, result, pos, log):
    errors = []
    expected = (60, 3600, 1_000_000, 4, 10_000_000, True, 1920, 1080)
    load = tuple(data.get(k) for k in ('hz', 'frames', 'rate', 'channels', 'capacity', 'envelope', 'width', 'height'))
    if load != expected or (pos['width'], pos['height']) != (1920, 1080):
        errors.append('Expected 60 s at 60 Hz, 4 x 1 MSa/s, 10 s peak envelope at 1920 x 1080')
    calibrated = result['method'] == 'gdi' or (result['method'] == 'dxgi-duplication' and result.get('duplicationCalibrated'))
    if result['panelHz'] != 60 or not calibrated:
        errors.append('Expected a calibrated 60 Hz desktop pixel observer')
    if result['invalidColourReads'] or result['notCovered']:
        errors.append('Invalid colours or uncovered batches')
    # 即使每秒只读到一张图，十秒窗口也可能覆盖全部批次。用不同色标的比例校验实际更新。
    if result['unobservedPercent'] > 5:
        errors.append('More than 5% of desktop batch IDs were not observed directly')
    if not trace_complete(log):
        errors.append('Incomplete PresentMon session, lost ETW events or recorder error')
    present = result.get('present', {})
    if present.get('unknown') != 0 or present.get('missedPercent', 100) >= 1:
        errors.append('Missing display timestamps or missed refresh slots >= 1%')
    if result['uiRecords'] + 2 < result['distinctObserved'] or not (0 < (result['uiRecordP95Ms'] or 0) <= 12):
        errors.append('UI measurements missing or UI recording P95 > 12 ms')
    if not (0 <= result['readyToCoveredP95Ms'] <= 50):
        errors.append('Batch ready to visible window P95 > 50 ms')
    return errors


def decode_recorder_log(raw):
    # Windows 重定向的 PresentMon 日志带 UTF-16 BOM，其他运行器写 UTF-8。
    if raw.startswith((codecs.BOM_UTF16_LE, codecs.BOM_UTF16_BE)):
        return raw.decode('utf-16')
    return raw.decode('utf-8-sig', errors='replace')


def report(directory):
    data = json.loads((directory / 'batches.json').read_text())
    pos = json.loads((directory / 'positions.json').read_text())
    with (directory / 'desktop.csv').open(newline='') as f:
        result = analyze(data, csv.DictReader(f), (directory / 'method.txt').read_text().strip())
    rate_file = directory / 'panel-hz.txt'
    result['panelHz'] = int(rate_file.read_text()) if rate_file.exists() else None
    if (directory / 'present.csv').is_file():
        result['present'] = present_stats(directory, data, pos['pid'], result['panelHz'])
    errors = acceptance(data, result, pos, decode_recorder_log((directory / 'chart.log').read_bytes()))
    return result | {'passed': not errors, 'failures': errors}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    try:
        result = report(args.directory)
    except (ValueError, TypeError, KeyError, IndexError, OSError, csv.Error) as exc:
        result = {'passed': False, 'failures': [str(exc)]}
    text = json.dumps(result, indent=2)
    if args.directory.is_dir():
        (args.directory / 'analysis.json').write_text(text + '\n', encoding='utf-8')
    print(text)
    sys.exit(0 if result['passed'] else 1)
