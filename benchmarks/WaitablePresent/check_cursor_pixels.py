"""Compare final desktop plot pixels with and without the native trial cursor."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from PIL import ImageChops, ImageGrab

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'DesktopDisplay'))
from panel import panel_rate, wait_for_desktop, verify_primary_probe


def capture(chart, directory, mode):
    directory.mkdir()
    env = dict(os.environ, PLOTSHARP_FRAME_TRANSPORT='plot-cache', PLOTSHARP_FRAME_POINTER=mode,
               PLOTSHARP_FRAME_ORDER='wait-first', PLOTSHARP_PRESENT_INTERVAL='0', PLOTSHARP_MAX_LATENCY='1')
    with (directory / 'chart.log').open('w') as log, subprocess.Popen([chart, '3', directory], env=env,
            stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW) as host:
        try:
            deadline = time.monotonic() + 30
            while not (directory / 'positions.json').exists():
                if host.poll() is not None or time.monotonic() >= deadline:
                    raise ValueError('Host did not open')
                time.sleep(.05)
            pos = json.loads((directory / 'positions.json').read_text())
            verify_primary_probe(pos['x'], pos['y0'])
            left = pos['x'] - pos['width'] + 2
            top = pos['y0'] - round(5 * pos['height'] / 7)
            box = (left, top, left + pos['width'], top + pos['height'])
            while time.monotonic() < deadline and host.poll() is None:
                image = ImageGrab.grab(bbox=box).convert('RGB')
                rgb = image.getpixel((pos['x']-left, pos['y0']-top))
                inverse = image.getpixel((pos['x']-left, pos['y1']-top))
                if not all(v % 16 == 8 and v + w == 255 for v, w in zip(rgb, inverse)):
                    continue
                batch = sum(v // 16 << shift for v, shift in zip(rgb, (8, 4, 0)))
                if batch == 0:
                    (directory / 'observer.ready').touch(exist_ok=True)
                if batch == 300:
                    if host.wait(timeout=5) != 0:
                        raise ValueError('Host failed after the final frame')
                    return image
            raise ValueError('Terminal batch was not observed')
        finally:
            if host.poll() is None:
                host.terminate()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('chart', type=Path)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    directory = args.directory.resolve()
    directory.mkdir(parents=True, exist_ok=False)
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    wait_for_desktop()
    with panel_rate(60):
        idle = capture(args.chart.resolve(), directory / 'off', 'off')
        sweep = capture(args.chart.resolve(), directory / 'sweep', 'sweep')
    cursor = json.loads((directory / 'sweep/cursor.json').read_text())
    sample = cursor['readings'][-1]
    x = cursor['inputs'][sample['seq'] - 1]['x'] - 68
    bounds = ImageChops.difference(idle, sweep).getbbox()
    if sample['batch'] != 300 or len(sample['values']) != 4 or bounds is None or not (
            x-2 <= bounds[0] <= x <= bounds[2] <= x+2 and bounds[3]-bounds[1] >= idle.height-10):
        raise ValueError(f'Unexpected desktop cursor bounds {bounds}, expected x={x}')
    result = dict(batch=300, cursorColumn=x, differenceBounds=bounds, samples=sample['values'])
    (directory / 'pixels.json').write_text(json.dumps(result, indent=2))
    print(result)
