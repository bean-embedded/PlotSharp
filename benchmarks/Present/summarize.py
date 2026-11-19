"""按进程、QPC 稳态区间和交换链读取 PresentMon 2.6 --v1_metrics --qpc_time 输出。不按时间邻近猜测对应的数据批。"""
import argparse
import csv
import gzip
import json
import math
from collections import defaultdict
from pathlib import Path


def read_text(path):
    opener = gzip.open if path.suffix == '.gz' else open
    return opener(path, 'rt', encoding='utf-8-sig', newline='')


def distribution(values):
    if not values:
        return None
    values = sorted(values)
    return {'count': len(values), 'p50': values[math.ceil(.50 * len(values)) - 1],
            'p95': values[math.ceil(.95 * len(values)) - 1], 'max': values[-1]}


def summarize(report, rows):
    begin, end = report['feed']['begin'], report['feed']['finish']
    hz = report['stopwatchFrequency']
    groups = defaultdict(list)
    for row in rows:
        if int(row['ProcessID']) != report['processId']:
            continue
        qpc = int(row['QPCTime'])
        if begin <= qpc <= end:
            groups[row['SwapChainAddress']].append((row, qpc))
    if not groups:
        raise ValueError('没有属于本进程、且 Present 调用发生在稳态 QPC 区间内的记录。')
    result = []
    for chain, records in groups.items():
        shown = []
        dropped = unknown = 0
        for row, qpc in records:
            if row['Dropped'] == '1':
                dropped += 1
                continue
            # 缺时间戳、未知或零时延都不冒充“马上呈现”。跨出稳态尾部的显示不参与分位数。
            try:
                delay = float(row['msUntilDisplayed'])
            except ValueError:
                delay = math.nan
            if row['Dropped'] != '0' or not math.isfinite(delay) or delay <= 0:
                unknown += 1
            else:
                displayed = qpc + round(hz * delay / 1000)
                if displayed <= end:
                    shown.append((displayed, delay))
        shown.sort()
        gaps = [(b[0] - a[0]) * 1000 / hz for a, b in zip(shown, shown[1:])]
        result.append({'swapChain': chain, 'presentCalls': len(records), 'dropped': dropped, 'unknown': unknown,
                       'displayedInWindow': len(shown), 'displayedAfterWindow': len(records)-dropped-unknown-len(shown),
                       'presentToDisplayedMs': distribution([delay for _, delay in shown]),
                       'displayIntervalMs': distribution(gaps)})
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path); parser.add_argument('csv', type=Path)
    args = parser.parse_args()
    with read_text(args.report) as report, read_text(args.csv) as events:
        print(json.dumps(summarize(json.load(report), csv.DictReader(events)), indent=2))
