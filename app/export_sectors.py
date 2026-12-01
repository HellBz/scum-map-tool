# export_sectors.py — block-pngs -> scum-sektorkarten (Z4..D0, 3x3km je sektor).
#
#   python export_sectors.py            # alle sektoren nach island_work/sectors/
#
# sektor-raster: 5x5 zellen a 3km, geankert an den weltgrenzen (heightmap-extent).
# buchstabe = zeile sued->nord: Z,A,B,C,D | zahl = spalte ost->west gespiegelt:
# welt-x laeuft im bild nach links, also spalte 4 = westen (wie auf der offiziellen karte).
import os, math, json
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None

HERE = os.path.dirname(os.path.abspath(__file__))
WORK = os.path.join(HERE, 'island_work')
BLOCKS = os.path.join(WORK, 'blocks')
OUT = os.path.join(WORK, 'sectors')
os.makedirs(OUT, exist_ok=True)

# --- gleiche geometrie wie render_island.py ----------------------------------
SIZE = 2048; FOV = 4.0; ALT = 5000.0; OVERLAP = 0.15; BLOCK_M = 2000.0; CROP = 20
footprint_m = 2.0 * ALT * math.tan(math.radians(FOV / 2.0))
m_per_px = footprint_m / SIZE
step_m = footprint_m * (1.0 - OVERLAP)
tpb = max(1, math.ceil(BLOCK_M / step_m)) + 1
bcm = BLOCK_M * 100.0

_hm = np.loadtxt(os.path.join(HERE, 'data', 'heightmap_fine.csv'), delimiter=',')
_hx, _hy = np.unique(_hm[:, 0]), np.unique(_hm[:, 1])
_hz = np.full((len(_hx), len(_hy)), np.nan)
_hz[np.searchsorted(_hx, _hm[:, 0]), np.searchsorted(_hy, _hm[:, 1])] = _hm[:, 2]
land = np.nan_to_num(_hz) > 0
x0i, x1i = np.where(land.any(axis=1))[0][[0, -1]]
y0i, y1i = np.where(land.any(axis=0))[0][[0, -1]]
BX0, BY0 = _hx[x0i], _hy[y0i]
BX1, BY1 = _hx[min(x1i+1, len(_hx)-1)], _hy[min(y1i+1, len(_hy)-1)]
IX0, IX1, IY0, IY1 = BX0, BX1, BY0, BY1   # margin 0
SEA = np.array([32, 86, 110], np.uint8)

# weltgrenzen -> sektorzellen (3km = 300000 cm)
SEC = 3000.0 * 100.0
NCOL = math.ceil((IX1 - IX0) / SEC)
NROW = math.ceil((IY1 - IY0) / SEC)
# exakter anker: sektorgrenzen auf die weltgrenzen ausgerichtet
SX0 = IX0; SY0 = IY0
LETTERS = ['Z', 'A', 'B', 'C', 'D']

def block_anchor(bx, by):
    east_m = BX0/100 + bx*BLOCK_M + (tpb - 0.5)*step_m + footprint_m/2
    north_m = BY0/100 + by*BLOCK_M + (tpb - 0.5)*step_m + footprint_m/2
    return (int((IX1/100 - east_m) / m_per_px),
            int((IY1/100 - north_m) / m_per_px))

# sektor (col 0..4 von westen->osten in welt, row 0..4 sued->nord)
# bild-x: px = (IX1 - x_welt)/mpp  -> linker rand des sektors = hoeherer x_wert
def export(col, row):
    wx1 = SX0 + (col + 1) * SEC          # oestliche (linke) weltkante des sektors... +x->links
    wx0 = SX0 + col * SEC                # westliche (rechte) weltkante
    wy0 = SY0 + row * SEC                # suedliche (untere) weltkante
    wy1 = SY0 + (row + 1) * SEC          # noerdliche (obere)
    # sektor-bild: +x->links, +y->oben  =>  px0 = ost-kante, py0 = nord-kante
    px0 = int(round((IX1 - wx1) / 100.0 / m_per_px))
    px1 = int(round((IX1 - wx0) / 100.0 / m_per_px))
    py0 = int(round((IY1 - wy1) / 100.0 / m_per_px))
    py1 = int(round((IY1 - wy0) / 100.0 / m_per_px))
    w, h = px1 - px0, py1 - py0
    canvas = np.full((h, w, 3), SEA, np.uint8)
    for f in sorted(os.listdir(BLOCKS)):
        if not f.endswith('.png'): continue
        bx, by = int(f[:2]), int(f[3:5])
        ax, ay = block_anchor(bx, by); ax += CROP; ay += CROP
        img = np.asarray(Image.open(os.path.join(BLOCKS, f)))[CROP:, CROP:]
        # schnitt sektor-rect [px0..px1)x[py0..py1) mit block-rect
        rx0, rx1 = max(px0, ax), min(px1, ax + img.shape[1])
        ry0, ry1 = max(py0, ay), min(py1, ay + img.shape[0])
        if rx1 <= rx0 or ry1 <= ry0: continue
        canvas[ry0-py0:ry1-py0, rx0-px0:rx1-px0] = \
            img[ry0-ay:ry1-ay, rx0-ax:rx1-ax]
    name = f'{LETTERS[row]}{col}'
    out = os.path.join(OUT, f'{name}.png')
    Image.fromarray(canvas).save(out)
    print(f'{name}: {w}x{h}px -> {out}')
    return name

names = []
for row in range(NROW):
    for col in range(NCOL):
        names.append(export(col, row))
json.dump({'sectors': names, 'sector_m': 3000.0},
          open(os.path.join(OUT, 'sectors.json'), 'w'), indent=1)
print('fertig:', len(names), 'sektoren')
