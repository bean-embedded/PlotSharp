"""Windows-only pixel proof for both Present1 modes; no desktop images are saved."""
import argparse
import ctypes
import hashlib
import json
import os
import subprocess
import sys
import time
from pathlib import Path

from PIL import ImageGrab

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'DesktopDisplay'))
from panel import panel_rate, verify_primary_probe, wait_for_desktop

WIDTH, HEIGHT, CAPACITY, RATE, HZ = 1920, 1080, 10_000_000, 1_000_000, 60


def colour(batch):
    return bytes(8 + 16 * ((batch >> shift) & 15) for shift in (8, 4, 0))


def check_history(image, y0, y1, batch):
    # 独立地从样本时钟推算每一列所属批次。这两行穿过真实的 CH1、CH2 波形。
    end = CAPACITY + batch * RATE // HZ
    left = (end - 1) * WIDTH // CAPACITY + 1 - WIDTH
    expected = bytearray()
    for col in range(left, left + WIDTH):
        limit = min(end, ((col + 1) * CAPACITY + WIDTH - 1) // WIDTH)
        expected.extend(colour(max(0, ((limit - CAPACITY) * HZ + RATE - 1) // RATE)))
    for y, row in [(y0, bytes(expected)), (y1, bytes(255 - v for v in expected))]:
        actual = image.crop((0, y, WIDTH, y + 1)).tobytes()
        if actual != row:
            x = next(i // 3 for i, (a, b) in enumerate(zip(actual, row)) if a != b)
            raise ValueError(f'Batch {batch}, history mismatch at ({x}, {y})')


def capture(chart, folder, mode):
    folder.mkdir()
    env = dict(os.environ, PLOTSHARP_FRAME_TRANSPORT='columns-' + mode, PLOTSHARP_FRAME_ORDER='wait-first',
               PLOTSHARP_MAX_LATENCY='1', PLOTSHARP_PRESENT_INTERVAL='1')
    with (folder / 'chart.log').open('w') as log, subprocess.Popen([chart, '3', folder], env=env,
            stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW) as host:
        hashes = {}
        try:
            deadline = time.monotonic() + 25
            while not (folder / 'positions.json').is_file():
                if host.poll() is not None or time.monotonic() >= deadline:
                    raise RuntimeError(f'Chart startup failed: {log.name}')
                time.sleep(.05)
            pos = json.loads((folder / 'positions.json').read_text())
            verify_primary_probe(pos['x'], pos['y0'])
            y0 = round(5 * HEIGHT / 7)
            y1 = round(4 * HEIGHT / 7)
            left, top = pos['x'] - WIDTH + 1, pos['y0'] - y0
            while time.monotonic() < deadline and host.poll() is None:
                image = ImageGrab.grab(bbox=(left, top, left + WIDTH, top + HEIGHT)).convert('RGB')
                rgb = image.getpixel((WIDTH - 1, y0))
                if any(v % 16 != 8 for v in rgb):
                    continue
                batch = sum((v // 16) << s for v, s in zip(rgb, (8, 4, 0)))
                if batch in hashes:
                    continue
                check_history(image, y0, y1, batch)
                hashes[batch] = hashlib.sha256(image.tobytes()).hexdigest()
                if batch == 0:
                    (folder / 'observer.ready').touch()
                if batch == 300:
                    break
            if 0 not in hashes or 300 not in hashes or host.wait(timeout=5) != 0:
                raise RuntimeError(f'Incomplete pixel proof: {log.name}')
        finally:
            if host.poll() is None:
                host.terminate()
    return hashes


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('chart', type=Path)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    wait_for_desktop()
    args.directory.mkdir(parents=True, exist_ok=False)
    with panel_rate(60):
        results = {mode: capture(args.chart.resolve(), args.directory.resolve() / mode, mode) for mode in ('full', 'scroll')}
    full, scroll = results['full'], results['scroll']
    common = sorted(full.keys() & scroll.keys())
    if not any(n % 5 for n in common) or any(full[n] != scroll[n] for n in common):
        raise ValueError('Full-frame and scroll desktop images differ or no partial tail was compared')
    summary = dict(checkedRowsPerFrame=2, width=WIDTH, height=HEIGHT, identicalFrames=common, hashes=results)
    (args.directory / 'pixels.json').write_text(json.dumps(summary, indent=2))
    print(f'Validated history on {len(full)} full / {len(scroll)} scroll images; {len(common)} matching complete images')
