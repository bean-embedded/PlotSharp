"""Short desktop pixel check for the cached PlotView scenario. Retains only counts."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import subprocess
import time

from PIL import ImageGrab

from panel import panel_rate, verify_primary_probe, wait_for_desktop


def proof(chart, directory):
    directory.mkdir(parents=True, exist_ok=False)
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    env = dict(os.environ, PLOTSHARP_PLOT_TRIAL='idle')
    with (directory / 'chart.log').open('w') as log, subprocess.Popen([chart, '3', directory], env=env,
            stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW) as host:
        try:
            deadline = time.monotonic() + 25
            while not (directory / 'positions.json').exists():
                if host.poll() is not None or time.monotonic() > deadline:
                    raise ValueError('Chart did not open')
                time.sleep(.05)
            pos = json.loads((directory / 'positions.json').read_text())
            verify_primary_probe(pos['x'], pos['y0'])
            width, height = pos['width'], pos['height']
            left = pos['x'] - width + 2
            top = pos['y0'] - round(5 * height / 7)
            # 仅回读曲线区和上下轴标签，检测真实客户区内的像素。
            while time.monotonic() < deadline and host.poll() is None:
                image = ImageGrab.grab(bbox=(left, top - 32, left + width, top + height + 70)).convert('RGB')
                def pixel(x, y):
                    return image.getpixel((x, y + 32))
                a = pixel(width - 2, pos['y0'] - top)
                b = pixel(width - 2, pos['y1'] - top)
                if not all(v % 16 == 8 and v + w == 255 for v, w in zip(a, b)):
                    continue
                batch = sum((v // 16) << s for v, s in zip(a, (8, 4, 0)))
                if batch == 0:
                    (directory / 'observer.ready').touch(exist_ok=True)
                if batch != 300:
                    continue
                # 终态恰好是整列。避开标线和列边缘，在历史窗口等距抽查两路真实波形色标。
                samples = 0
                for x in range(10, width - 10, 17):
                    if min(abs(x - width * f) for f in (.25, .5, .75)) < 4:
                        continue
                    col = 960 + x  # 预填 10 秒，5 秒后左端位于绝对时间列 960。
                    limit = ((col + 1) * 10_000_000 + width - 1) // width
                    n = max(0, ((limit - 10_000_000) * 60 + 999_999) // 1_000_000)
                    expected = tuple(8 + 16 * ((n >> s) & 15) for s in (8, 4, 0))
                    if pixel(x, pos['y0'] - top) != expected or pixel(x, pos['y1'] - top) != tuple(255 - v for v in expected):
                        raise ValueError(f'Incorrect history column at {x}')
                    samples += 1
                def ink(t):
                    return max(t) < 220
                label_ink = sum(ink(pixel(x, y)) for x in range(8, width-8) for y in range(height+4, height+62))
                # 当前明亮主题的两条彩色虚线穿过绘图区顶部。检验中间区域的实际笔画。
                counts = []
                for fraction, is_a in ((.25, True), (.75, False)):
                    points = (pixel(x, y) for x in range(int(width*fraction)-3, int(width*fraction)+4) for y in range(45, 135))
                    counts.append(sum((r-g > 40 and g-b > 35) if is_a else (g-r > 25 and abs(b-g) < 15) for r,g,b in points))
                if min(counts) < 10 or label_ink < 10:
                    raise ValueError(f'Missing marker or axis text: {counts}, {label_ink}')
                summary = dict(batch=batch, historyColumns=samples, markerPixels=counts, axisTextPixels=label_ink)
                (directory / 'pixels.json').write_text(json.dumps(summary, indent=2))
                if host.wait(timeout=5) != 0:
                    raise RuntimeError('Chart failed after pixel check')
                return summary
            raise ValueError('Terminal batch did not reach desktop')
        finally:
            if host.poll() is None:
                host.terminate()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('chart', type=Path)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    wait_for_desktop()
    with panel_rate(60):
        print(proof(args.chart.resolve(), args.directory.resolve()))
