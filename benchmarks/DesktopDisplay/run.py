"""Run the native chart and its two-pixel desktop observer on an interactive Windows desktop."""
import argparse
import json
from pathlib import Path
import subprocess
import time

from panel import test_gpu_preference, panel_rate, verify_primary_probe, wait_for_desktop


def run(chart, observer, directory, seconds, presentmon, calibration_only=False, fullscreen_host=False, observer_method="gdi"):
    directory.mkdir(parents=True, exist_ok=False)
    host_args = [chart, str(seconds), str(directory)]
    if fullscreen_host:
        host_args.append('--fullscreen-host')
    with (directory / 'chart.log').open('w') as log, subprocess.Popen(
        host_args, stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW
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
            command = [observer, str(pos['x']), str(pos['y0']), str(pos['y1']), str(directory), str(seconds + 12)]
            if calibration_only:
                command.append('--calibration-only')
            subprocess.run(command, check=True, timeout=seconds + 20)
            (directory / 'method.txt').write_text('calibration-only' if calibration_only else observer_method)
            if host.wait(timeout=seconds + 15 if calibration_only else 15) != 0:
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
    parser.add_argument('--calibration-only', action='store_true',
                        help='Stop GDI reads after calibration to isolate observer cost in the PresentMon trace')
    parser.add_argument('--fullscreen-host', action='store_true', help='Diagnostic fullscreen surface with the same physical plot area')
    parser.add_argument("--observer-method", choices=["gdi", "dxgi-duplication"], default="gdi")
    parser.add_argument("--low-power-gpu", action="store_true", help="Temporarily prefer the low-power adapter for these two test executables")
    parser.add_argument("--presentmon", type=Path)
    parser.add_argument("--panel-hz", type=int, choices=[60], help="Temporarily use 60 Hz and restore the previous rate on exit")
    args = parser.parse_args()
    if args.fullscreen_host and not args.calibration_only:
        parser.error('--fullscreen-host requires --calibration-only because the probe pixels move')
    wait_for_desktop()
    with test_gpu_preference((args.chart, args.observer), args.low_power_gpu), panel_rate(args.panel_hz) as actual_hz:
        run(args.chart.resolve(), args.observer.resolve(), args.directory.resolve(), args.seconds, args.presentmon, args.calibration_only, args.fullscreen_host, args.observer_method)
        (args.directory / 'panel-hz.txt').write_text(str(actual_hz))
