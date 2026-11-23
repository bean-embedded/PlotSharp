"""Compare swap-chain traces, including trials that stop pixel reads after calibration."""
import argparse
import csv
import json
from pathlib import Path

from analyze import decode_recorder_log, present_stats, trace_complete, p95


def diagnose(directory):
    if not trace_complete(decode_recorder_log((directory / 'chart.log').read_bytes())):
        raise ValueError('Incomplete PresentMon trace')
    data = json.loads((directory / 'batches.json').read_text())
    pos = json.loads((directory / 'positions.json').read_text())
    panel_hz = int((directory / 'panel-hz.txt').read_text())
    first, last = data['ready'][data['warmup'] + 1], data['ready'][-1]
    renders = [r['ms'] for r in data['render'] if first <= r['qpc'] <= last]
    method = (directory / 'method.txt').read_text().strip()
    steady_reads = 0
    calibrated = False
    with (directory / 'desktop.csv').open(newline='') as f:
        for row in csv.DictReader(f):
            qpc = int(row['qpc'])
            calibrated |= qpc < first and int(row['id']) == 0
            steady_reads += first <= qpc <= last
    if not calibrated or method not in ('gdi', 'calibration-only') or (method == 'gdi') != bool(steady_reads):
        raise ValueError('Observer record contradicts the declared measurement method')
    return {'method': method, 'steadyPixelReads': steady_reads, 'panelHz': panel_hz,
            'fullscreenHost': data.get('fullscreenHost', False), 'plotSize': [pos['width'], pos['height']],
            'uiRecordP95Ms': p95(renders), 'uiRecords': len(renders),
            'present': present_stats(directory, data, pos['pid'], panel_hz)}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    print(json.dumps(diagnose(args.directory), indent=2))
