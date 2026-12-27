"""Turns design/icons/*.svg and the logo into Android vector drawables, a WPF resource dictionary and trey.ico.
Run after changing an icon, or after using one on the phone for the first time:  python tools/icons.py
"""
import glob, os, re, struct, zlib
import xml.etree.ElementTree as ET

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SVG = '{http://www.w3.org/2000/svg}'
f = lambda v: ('%.3f' % v).rstrip('0').rstrip('.')


def to_path(el):
    a = lambda k, d=0.0: float(el.get(k, d))
    tag = el.tag.replace(SVG, '')
    if tag == 'path':
        return el.get('d')
    if tag == 'line':
        return f"M{f(a('x1'))} {f(a('y1'))}L{f(a('x2'))} {f(a('y2'))}"
    if tag in ('polyline', 'polygon'):
        n = re.findall(r'-?[\d.]+', el.get('points'))
        p = [f'{n[i]} {n[i+1]}' for i in range(0, len(n), 2)]
        return 'M' + 'L'.join(p) + ('Z' if tag == 'polygon' else '')
    if tag in ('circle', 'ellipse'):
        rx, ry = (a('r'), a('r')) if tag == 'circle' else (a('rx'), a('ry'))
        cx, cy = a('cx'), a('cy')
        return f'M{f(cx-rx)} {f(cy)}a{f(rx)} {f(ry)} 0 1 0 {f(2*rx)} 0a{f(rx)} {f(ry)} 0 1 0 {f(-2*rx)} 0Z'
    if tag == 'rect':
        x, y, w, h = a('x'), a('y'), a('width'), a('height')
        r = float(el.get('rx') or el.get('ry') or 0)
        if not r:
            return f'M{f(x)} {f(y)}h{f(w)}v{f(h)}h{f(-w)}Z'
        c = lambda dx, dy: f'a{f(r)} {f(r)} 0 0 1 {f(dx)} {f(dy)}'
        return (f'M{f(x+r)} {f(y)}h{f(w-2*r)}{c(r, r)}v{f(h-2*r)}{c(-r, r)}h{f(2*r-w)}{c(-r, -r)}v{f(2*r-h)}{c(r, -r)}Z')
    raise SystemExit(f'cannot convert <{tag}>')


def android(name, paths, out):
    body = ''.join(
        f'    <path android:pathData="{p}" android:strokeColor="#FFFFFFFF" android:strokeWidth="1.75" '
        f'android:strokeLineCap="round" android:strokeLineJoin="round" />\n' for p in paths)
    text = ('<vector xmlns:android="http://schemas.android.com/apk/res/android" android:width="24dp" android:height="24dp" '
            f'android:viewportWidth="24" android:viewportHeight="24">\n{body}</vector>\n')
    open(f'{out}/ic_{name.replace("-", "_")}.xml', 'w', encoding='utf-8', newline='\n').write(text)


def rounded(px, py, x, y, w, h, r):
    dx = max(x + r - px, px - (x + w - r), 0)
    dy = max(y + r - py, py - (y + h - r), 0)
    return x <= px <= x + w and y <= py <= y + h and dx * dx + dy * dy <= r * r


def logo_png(n):
    ss, k, rows = 4, 96 / n, []
    for j in range(n):
        row = bytearray([0])
        for i in range(n):
            back = white = 0
            for sj in range(ss):
                for si in range(ss):
                    px, py = (i + (si + .5) / ss) * k, (j + (sj + .5) / ss) * k
                    if rounded(px, py, 0, 0, 96, 96, 22):
                        back += 1
                        if rounded(px, py, 18, 20, 60, 20, 10) or rounded(px, py, 38, 48, 20, 28, 8):
                            white += 1
            v = round(255 * white / back) if back else 0
            row += bytes([v, v, v, round(255 * back / ss ** 2)])
        rows.append(bytes(row))
    chunk = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', n, n, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(b''.join(rows), 9)) + chunk(b'IEND', b''))


def ico(path):
    sizes = [16, 20, 24, 32, 40, 48, 64, 256]
    pngs = [logo_png(s) for s in sizes]
    head, at = struct.pack('<HHH', 0, 1, len(sizes)), 6 + 16 * len(sizes)
    for s, p in zip(sizes, pngs):
        head += struct.pack('<BBBBHHII', s % 256, s % 256, 0, 0, 1, 32, len(p), at)
        at += len(p)
    open(path, 'wb').write(head + b''.join(pngs))


def main():
    res = f'{ROOT}/android/app/src/main/res'
    for d in ('drawable', 'mipmap-anydpi'):
        os.makedirs(f'{res}/{d}', exist_ok=True)
    kotlin = ''.join(open(k, encoding='utf-8').read() for k in glob.glob(f'{ROOT}/android/app/src/**/*.kt', recursive=True))
    os.makedirs(f'{ROOT}/windows/Trey/Assets', exist_ok=True)

    xaml = ['<!-- Made by tools/icons.py from design/icons. Do not edit. Stroke them: 24 grid, 1.75 wide, round caps and joins. -->',
            '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">']
    for file in sorted(glob.glob(f'{ROOT}/design/icons/*.svg')):
        name = os.path.basename(file)[:-4]
        paths = [to_path(e) for e in ET.parse(file).getroot().iter() if e.tag != f'{SVG}svg' and e.tag != f'{SVG}g']
        if re.search(rf'\bic_{name.replace("-", "_")}\b', kotlin):  # Some are only on the laptop.
            android(name, paths, f'{res}/drawable')
        key = 'Icon.' + ''.join(p.capitalize() for p in name.split('-'))
        # Each path starts at its own origin; a relative first move would otherwise continue from the last one.
        joined = ' '.join('M0 0' + p if p[0] == 'm' else p for p in paths)
        xaml.append(f'  <StreamGeometry x:Key="{key}">{joined}</StreamGeometry>')
    xaml.append('</ResourceDictionary>')
    open(f'{ROOT}/windows/Trey/Assets/Icons.xaml', 'w', encoding='utf-8', newline='\n').write('\n'.join(xaml) + '\n')

    # Adaptive icon: 108 canvas, the logo's 96 square fills the visible 72 in the middle.
    ns = 'xmlns:android="http://schemas.android.com/apk/res/android"'
    bar = 'M28 20h40a10 10 0 0 1 0 20h-40a10 10 0 0 1 0 -20Z'
    drop = 'M46 48h4a8 8 0 0 1 8 8v12a8 8 0 0 1 -8 8h-4a8 8 0 0 1 -8 -8v-12a8 8 0 0 1 8 -8Z'
    mark = f'<path android:fillColor="#FFFFFFFF" android:pathData="{bar}" /><path android:fillColor="#FFFFFFFF" android:pathData="{drop}" />'
    w = lambda p, t: open(f'{res}/{p}', 'w', encoding='utf-8', newline='\n').write(t + '\n')
    w('drawable/ic_launcher_mark.xml', f'<vector {ns} android:width="108dp" android:height="108dp" android:viewportWidth="108" android:viewportHeight="108">'
      f'<group android:translateX="24" android:translateY="24" android:scaleX="0.625" android:scaleY="0.625">{mark}</group></vector>')
    w('drawable/ic_mark.xml', f'<vector {ns} android:width="24dp" android:height="24dp" android:viewportWidth="96" android:viewportHeight="96">{mark}</vector>')
    w('mipmap-anydpi/ic_launcher.xml', f'<adaptive-icon {ns}><background android:drawable="@android:color/black" />'
      '<foreground android:drawable="@drawable/ic_launcher_mark" /><monochrome android:drawable="@drawable/ic_launcher_mark" /></adaptive-icon>')
    ico(f'{ROOT}/windows/Trey/Assets/trey.ico')


if __name__ == '__main__':
    main()
