"""Turns design/icons/*.svg and the logo into Android vector drawables, a WPF resource dictionary, logo.svg and trey.ico.
Run after changing an icon, or after using one on the phone for the first time:  python tools/icons.py
"""
import glob, math, os, re, struct, zlib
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


# The logo: two links that hold each other. The wide one is the bar on the laptop, the upright one the phone. Together a T.
# On a 96 grid: stroke, both links as (left, top, right, bottom), and the gap where one passes over the other.
LOGO = 8.5, (14, 16, 82, 49), (35, 27.5, 61, 83), 3
# In small icons the same drawing sits on whole pixels. Below 24 there is no room for links: two solid pieces.
SMALL = {16: (0, (2, 3, 14, 7), (6, 8, 10, 14), 0), 20: (0, (3, 4, 17, 9), (7, 10, 13, 18), 0),
         24: (2, (3, 4, 21, 12), (9, 7, 15, 21), 1), 30: (3, (4, 5, 26, 15), (11, 9, 19, 26), 1),
         32: (3, (4, 5, 28, 16), (12, 9, 20, 28), 1), 36: (3, (5, 6, 31, 18), (13, 10, 23, 31), 1)}
CORNER, WHITE, MINT = 22, '#FFFFFF', '#5FE3A1'  # The mint of the connected dot.


def links():
    """Outlines of the two links, each open where the other one passes over it."""
    w, (l, t, r, b), (dl, dt, dr, db), gap = LOGO
    g = lambda v: ('%.2f' % v).rstrip('0').rstrip('.')
    arc = lambda q, turn, x, y: f'A{g(q)} {g(q)} 0 0 {turn} {g(x)} {g(y)}'
    o, i = (b - t) / 2, (b - t) / 2 - w
    bar = (f'M{g(dl-gap)} {g(b)}H{g(l+o)}{arc(o, 1, l+o, t)}H{g(r-o)}{arc(o, 1, r-o, b)}H{g(dl+w+gap)}V{g(b-w)}'
           f'H{g(r-o)}{arc(i, 0, r-o, t+w)}H{g(l+o)}{arc(i, 0, l+o, b-w)}H{g(dl-gap)}Z')
    o, i, cut = (dr - dl) / 2, (dr - dl) / 2 - w, b - w - gap
    at = lambda q: dl + o + math.sqrt(q * q - (dt + o - cut) ** 2)  # The upper end still is in the bend.
    drop = (f'M{g(at(o))} {g(cut)}{arc(o, 0, dl, dt+o)}V{g(db-o)}{arc(o, 0, dr, db-o)}V{g(b+gap)}H{g(dr-w)}V{g(db-o)}'
            f'{arc(i, 1, dl+w, db-o)}V{g(dt+o)}{arc(i, 1, at(i), cut)}Z')
    return bar, drop


def logo_png(n):
    k, (w, bar, drop, gap) = (1, SMALL[n]) if n in SMALL else (96 / n, LOGO)
    size, corner, ss, rows = n * k, CORNER / 96 * n * k, 4, []

    def deep(x, y, box, q=None):  # How far inside the outline of a round-ended box.
        l, t, r, b = box
        q = q or min(r - l, b - t) / 2
        return q - math.hypot(max(l + q - x, x - r + q, 0), max(t + q - y, y - b + q, 0))

    def colour(x, y):
        a, b = deep(x, y, bar), deep(x, y, drop)
        if 0 <= a <= (w or size) and not (w and y > (bar[1] + bar[3]) / 2 and drop[0] - gap < x < drop[0] + w + gap):
            return 255, 255, 255
        if 0 <= b <= (w or size) and not (w and x > (drop[0] + drop[2]) / 2 and bar[3] - w - gap < y < bar[3] + gap):
            return tuple(bytes.fromhex(MINT[1:]))
        return 0, 0, 0

    spots = [(s + .5) / ss for s in range(ss)]
    for j in range(n):
        row = bytearray([0])
        for i in range(n):
            hits = [colour((i + a) * k, (j + b) * k) for b in spots for a in spots if deep((i + a) * k, (j + b) * k, (0, 0, size, size), corner) >= 0]
            row += bytes([round(sum(c) / len(hits)) for c in zip(*hits)] if hits else (0, 0, 0)) + bytes([round(255 * len(hits) / ss ** 2)])
        rows.append(bytes(row))
    chunk = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', n, n, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(b''.join(rows), 9)) + chunk(b'IEND', b''))


def ico(path):
    # Title bar and taskbar at 100, 125 and 150 percent, then Explorer.
    sizes = [16, 20, 24, 30, 32, 36, 40, 48, 64, 96, 256]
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

    xaml = ['<!-- Made by tools/icons.py from design/icons. Do not edit. Stroke them: 24 grid, 1.75 wide, round caps and joins. The logo is filled, on a 96 grid. -->',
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
    bar, drop = links()
    xaml.append(f'  <StreamGeometry x:Key="Logo.Bar">{bar}</StreamGeometry>')
    xaml.append(f'  <StreamGeometry x:Key="Logo.Phone">{drop}</StreamGeometry>')
    xaml.append('</ResourceDictionary>')
    open(f'{ROOT}/windows/Trey/Assets/Icons.xaml', 'w', encoding='utf-8', newline='\n').write('\n'.join(xaml) + '\n')

    open(f'{ROOT}/design/logo.svg', 'w', encoding='utf-8', newline='\n').write(
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 96">\n  <rect width="96" height="96" rx="{CORNER}"/>\n'
        f'  <path fill="{WHITE}" d="{bar}"/>\n  <path fill="{MINT}" d="{drop}"/>\n</svg>\n')

    ns = 'xmlns:android="http://schemas.android.com/apk/res/android"'
    links_in = lambda phone: ''.join(f'<path android:fillColor="{c}" android:pathData="{p}" />' for c, p in ((WHITE, bar), (phone, drop)))
    mark = links_in(MINT)
    w = lambda p, t: open(f'{res}/{p}', 'w', encoding='utf-8', newline='\n').write(t + '\n')
    # The launcher shows the middle 72 of 108. The colours do not matter where the system tints the icon.
    w('drawable/ic_launcher_mark.xml', f'<vector {ns} android:width="108dp" android:height="108dp" android:viewportWidth="108" android:viewportHeight="108">'
      f'<group android:translateX="21.36" android:translateY="20.34" android:scaleX="0.68" android:scaleY="0.68">{mark}</group></vector>')
    # The mark alone, nearly as large as its box. Off: the phone's link in ink3, while the laptop is not there.
    for name, phone in ('ic_mark', MINT), ('ic_mark_off', '#75FFFFFF'):
        w(f'drawable/{name}.xml', f'<vector {ns} android:width="24dp" android:height="24dp" android:viewportWidth="76" android:viewportHeight="76">'
          f'<group android:translateX="-10" android:translateY="-11.5">{links_in(phone)}</group></vector>')
    w('mipmap-anydpi/ic_launcher.xml', f'<adaptive-icon {ns}><background android:drawable="@android:color/black" />'
      '<foreground android:drawable="@drawable/ic_launcher_mark" /><monochrome android:drawable="@drawable/ic_launcher_mark" /></adaptive-icon>')
    ico(f'{ROOT}/windows/Trey/Assets/trey.ico')


if __name__ == '__main__':
    main()
