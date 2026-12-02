# baut island.psb: 100 block-pngs als einzelne layer mit pixel-offsets.
# imagemagick: erstes bild = hintergrund/composite, danach layer bottom->top.
import json, os, shutil, subprocess, sys

WDIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'island_work')
OUT  = os.path.join(WDIR, 'island.psb')
lay  = json.load(open(os.path.join(WDIR, 'layout.json')))
W, H = lay['w'], lay['h']

MAGICK = shutil.which('magick') or (
    r'C:\Program Files\ImageMagick-7.1.2-Q16-HDRI\magick.exe'
    if os.path.exists(r'C:\Program Files\ImageMagick-7.1.2-Q16-HDRI\magick.exe')
    else 'magick')

def off(v):
    return f'{v:+d}' if v >= 0 else f'{v:d}'

args = [MAGICK, '-limit', 'memory', '2GiB', '-limit', 'map', '4GiB',
        '-size', f'{W}x{H}', 'xc:#20566e']          # meer-hintergrund als basis
for name in sorted(lay['blocks']):
    ax, ay, w, h = lay['blocks'][name]
    png = os.path.join(WDIR, 'blocks', name + '.png')
    args += ['(', png, '-repage', off(ax) + off(ay),
             '-set', 'label', name, ')']
args += ['-depth', '8', OUT]

print(' '.join(a if a != '(' and a != ')' else a for a in args[:14]), '...')
print(f'{len(lay["blocks"])} layer -> {OUT}', flush=True)
r = subprocess.run(args)
print('rc =', r.returncode)
