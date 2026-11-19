"""读取 PointerSweep 的原始报告，分开报告起步的合成尖峰、整轮 UI 等待和实际显示间隔。"""
import argparse
import csv
import json
from pathlib import Path

from composition_summary import analyze
from summarize import distribution, read_text, summarize


def marker_stats(report, rows=None):
    begin, finish = (report['measurement'][k] for k in ('begin', 'finish'))
    half_second = report['stopwatchFrequency'] // 2
    passes = [p for p in report['composition']['renderPasses'] if begin <= p['endQpc'] <= finish]
    startup = [p['durationMs'] for p in passes if p['endQpc'] < begin + half_second]
    waits = analyze(report)
    return {'moves': report['moves'], 'readouts': report['readouts'], 'uiAllocatedBytes': report['uiAllocatedBytes'],
            'geometryMs': distribution(report['geometryMs']), 'drawPassMs': distribution([p['durationMs'] for p in passes]),
            'first500msMaxDrawPassMs': max(startup, default=None),
            'requestToRenderMs': waits['requestToRenderMs'], 'unpairedAtEnd': waits['unpairedAtEnd'],
            'ambiguousRequests': waits['ambiguousRequests'], 'requestsOver30ms': len(waits['slow']),
            'cursorP95Ms': report['cursorP95Ms'], 'present': summarize(report, rows) if rows is not None else None}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path)
    parser.add_argument('csv', type=Path, nargs='?')
    args = parser.parse_args()
    with read_text(args.report) as f:
        report = json.load(f)
    if args.csv is not None:
        with read_text(args.csv) as f:
            result = marker_stats(report, csv.DictReader(f))
    else:
        result = marker_stats(report)
    print(json.dumps(result, indent=2))
