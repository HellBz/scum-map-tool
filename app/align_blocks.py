# align_blocks.py: block-uebergreifendes alignment via ueberlapp-matching.
# jede nachbarschaft (horiz.+vert.) liefert eine relative translation;
# lsq loest globale korrekturen -> island_work/align.json + korrigiert
# die anker in layout.json (damit vrt + web-views automatisch stimmen).
import os, json, math
import numpy as np
import cv2
from PIL import Image
Image.MAX_IMAGE_PIXELS = None

HERE = os.path.dirname(os.path.abspath(__file__))
WORK = os.path.join(HERE, 'island_work')
lay  = json.load(open(os.path.join(WORK, 'layout.json')))
# idempotent: alte korrektur aus align.json erst wieder abziehen
try:
    old = json.load(open(os.path.join(WORK, 'align.json')))
    for k, (dx, dy) in old.items():
        if k in lay['blocks']:
            lay['blocks'][k][0] -= dx
            lay['blocks'][k][1] -= dy
except Exception:
    pass
F    = 4                    # blocks_mid (1/4)
TOL  = 80                   # such-fenster in 1/4-px (~14m)
CONF = 0.55

def load(name):
    p = os.path.join(WORK, 'blocks_mid', name + '.jpg')
    if not os.path.exists(p): return None
    return np.asarray(Image.open(p).convert('L'), np.float32)

names = sorted(lay['blocks'])
idx   = {n: k for k, n in enumerate(names)}
edges = []
for name in names:
    bx, by = int(name[:2]), int(name[3:5])
    ax, ay, aw, ah = lay['blocks'][name]
    for dxn, dyn in ((1, 0), (0, 1)):
        nb = f'{bx+dxn:02d}_{by+dyn:02d}'
        if nb not in lay['blocks']: continue
        bx2, by2, bw, bh = lay['blocks'][nb]
        ox0, oy0 = max(ax, bx2), max(ay, by2)
        ox1, oy1 = min(ax+aw, bx2+bw), min(ay+ah, by2+bh)
        if ox1-ox0 < 400 or oy1-oy0 < 400: continue
        A, B = load(name), load(nb)
        if A is None or B is None: continue
        # ueberlapp in lokale 1/4-koords
        ra = [int((ox0-ax)/F), int((oy0-ay)/F), int((ox1-ox0)/F), int((oy1-oy0)/F)]
        rb = [int((ox0-bx2)/F), int((oy0-by2)/F), int((ox1-ox0)/F), int((oy1-oy0)/F)]
        tw = min(ra[2], 260); th = min(ra[3], 800)
        tx = ra[0] + (ra[2]-tw)//2; ty = ra[1] + (ra[3]-th)//2
        tpl = A[ty:ty+th, tx:tx+tw]
        if tpl.std() < 8: continue                    # flaeche ohne struktur
        sx0 = max(0, rb[0]-TOL); sy0 = max(0, rb[1]-TOL)
        sx1 = min(B.shape[1], rb[0]+rb[2]+TOL); sy1 = min(B.shape[0], rb[1]+rb[3]+TOL)
        win = B[sy0:sy1, sx0:sx1]
        if win.shape[0] < th or win.shape[1] < tw: continue
        res = cv2.matchTemplate(win, tpl, cv2.TM_CCOEFF_NORMED)
        _, conf, _, loc = cv2.minMaxLoc(res)
        if conf < CONF: continue
        # sub-pixel via parabola (nur im inneren, sonst int-position)
        def subx():
            r, c = loc
            if r <= 0 or r >= res.shape[1] - 1: return float(r)
            v0, v1, v2 = res[c, r-1], res[c, r], res[c, r+1]
            d = v0 - 2*v1 + v2
            return float(r) if d >= 0 else r + max(-1., min(1., 0.5*(v0-v2)/d))
        def suby():
            c, r = loc
            if r <= 0 or r >= res.shape[0] - 1: return float(r)
            v0, v1, v2 = res[r-1, c], res[r, c], res[r+1, c]
            d = v0 - 2*v1 + v2
            return float(r) if d >= 0 else r + max(-1., min(1., 0.5*(v0-v2)/d))
        lx, ly = subx(), suby()
        # insel-pos des template-ursprungs: via A vs via B
        isla_x = ax + tx*F; isla_y = ay + ty*F
        islb_x = bx2 + (sx0+lx)*F; islb_y = by2 + (sy0+ly)*F
        # korektur: c_b - c_a = isla - islb
        edges.append((idx[name], idx[nb], isla_x-islb_x, isla_y-islb_y, conf))

print(f'{len(edges)} nachbarschafts-messungen')
for e in sorted(edges, key=lambda t: t[4])[:5]:
    print('  schwach:', names[e[0]], '->', names[e[1]],
          f'd=({e[2]:.0f},{e[3]:.0f})px conf={e[4]:.2f}')

n = len(names)
rows, rhs = [], []
for a_i, b_i, mx, my, conf in edges:
    r = np.zeros(n); r[b_i] = 1.0; r[a_i] = -1.0
    rows.append(r); rhs.append((mx, my))
# schwacher prior: korrekturen bleiben nah am nominalen raster
for k in range(n):
    r = np.zeros(n); r[k] = 0.05
    rows.append(r); rhs.append((0.0, 0.0))
A = np.array(rows); rhs = np.array(rhs)
cx, *_ = np.linalg.lstsq(A, rhs[:, 0], rcond=None)
cy, *_ = np.linalg.lstsq(A, rhs[:, 1], rcond=None)

corr = {}
mag = []
for k, name in enumerate(names):
    dx, dy = int(round(cx[k])), int(round(cy[k]))
    corr[name] = [dx, dy]
    mag.append(math.hypot(dx, dy))
    # anker in layout.json direkt korrigieren
    lay['blocks'][name][0] += dx
    lay['blocks'][name][1] += dy
json.dump(corr, open(os.path.join(WORK, 'align.json'), 'w'))
json.dump(lay, open(os.path.join(WORK, 'layout.json'), 'w'))
mag = np.array(mag)
print(f'korrektur median {np.median(mag):.0f}px | p90 {np.percentile(mag,90):.0f}px '
      f'| max {mag.max():.0f}px (~{mag.max()*0.171:.0f}m)')
