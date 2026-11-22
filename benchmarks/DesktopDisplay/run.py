"""Run the native chart and its two-pixel desktop observer on an interactive Windows desktop."""
import argparse
import json
from pathlib import Path
import subprocess
import time

from panel import panel_rate, verify_primary_probe, wait_for_desktop


def run(chart, observer, directory, seconds, presentmon):
    directory.mkdir(parents=True, exist_ok=False)
    with (directory / 'chart.log').open('w') as log, subprocess.Popen(
        [chart, str(seconds), str(directory)], stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW
    ) as host:
        monitor = None
        try:
            if presentmon:
                monitor = subprocess.Popen([presentmon, '--process_id', str(host.pid), '--session_name', f'PlotSharp-{host.pid}',
                                            '--output_file', str(directory/'present.csv'), '--v1_metrics', '--qpc_time',
                                            '--no_console_stats', '--no_track_input', '--terminate_on_proc_exit',
                                            '--timed', str(seconds+32), '--terminate_after_timed'],
                                           stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW)
            start = time.monotonic()
            while not (directory / 'positions.json').exists():
                if host.poll() is not None or time.monotonic() - start > 40:
                    raise RuntimeError(f'Chart did not start, inspect {log.name}')
                time.sleep(.1)
            pos = json.loads((directory / 'positions.json').read_text())
            for y in (pos['y0'], pos['y1']):
                verify_primary_probe(pos['x'], y)
            subprocess.run([observer, str(pos['x']), str(pos['y0']), str(pos['y1']), str(directory), str(seconds + 12)],
                           check=True, timeout=seconds + 20)
            (directory / "method.txt").write_text("gdi")
            if host.wait(timeout=15) != 0:
                raise RuntimeError(f'Chart failed, inspect {log.name}')
            if monitor and (monitor.wait(timeout=60) != 0 or not (directory/'present.csv').is_file()):
                raise RuntimeError('PresentMon failed')
        finally:
            if host.poll() is None:
                host.terminate()
            if monitor and monitor.poll() is None:
                # Release only the ETW session created for this child before terminating the reader.
                subprocess.run(['logman', 'stop', f'PlotSharp-{host.pid}', '-ets'], capture_output=True)
                monitor.terminate()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('chart', type=Path)
    parser.add_argument('observer', type=Path)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--seconds', type=int, default=60, choices=range(2, 61), metavar='2..60')
    parser.add_argument("--presentmon", type=Path)
    parser.add_argument("--panel-hz", type=int, choices=[60], help="Temporarily use 60 Hz and restore the previous rate on exit")
    args = parser.parse_args()
    wait_for_desktop()
    with panel_rate(args.panel_hz) as actual_hz:
        run(args.chart.resolve(), args.observer.resolve(), args.directory.resolve(), args.seconds, args.presentmon)
        (args.directory / 'panel-hz.txt').write_text(str(actual_hz))
