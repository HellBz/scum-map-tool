#!/usr/bin/env python3
# sektor-bilder (2x2 bloecke, 25 stueck Z4..D0) aus island_cog.tif schneiden.
# full-res jpg (pruefbar) + 1600px preview (web-galerie). fenster in insel-px
# aus denselben zell-formeln wie die /island-ansicht.
import json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
IW = os.path.join(HERE, 'island_work')
GDAL = r'C:\Program Files\GDAL\gdal_translate.exe'
LET = 'ZABCD'
COL = '43210'
ONLY = set(sys.argv[1:])          # optional: nur bestimmte sektoren, z.B. Z4 A0

lay = json.load(open(os.path.join(IW, 'layout.json')))
mpp = lay['m_per_px']
CX0, CY0, CX1, CY1 = lay['content']           # raster-ursprung = content-ecke
RW, RH = int(round(CX1 - CX0)), int(round(CY1 - CY0))

def cell_left(bx):  return (15246.4 - (bx + 1) * 1500) / mpp
def cell_right(bx): return (15246.4 - bx * 1500) / mpp
def cell_top(by):   return (15247.56 - (by + 1) * 1500) / mpp
def cell_bot(by):   return (15247.56 - by * 1500) / mpp

os.makedirs(os.path.join(IW, 'sectors'), exist_ok=True)
os.makedirs(os.path.join(IW, 'sectors', 'prev'), exist_ok=True)
meta = {}

for sy in range(5):
    for sx in range(5):
        sec = LET[sy] + COL[sx]
        if ONLY and sec not in ONLY:
            continue
        l = cell_left(2 * sx + 1) - CX0          # -> raster-px
        t = cell_top(2 * sy + 1) - CY0
        r = cell_right(2 * sx) - CX0
        b = cell_bot(2 * sy) - CY0
        # rand-sektoren: bis zum content-rand erweitern (zell-grid endet bei
        # 5952m, weltgrenze bei 6198/6199m -> sonst fehlt der rand-streifen)
        if sx == 4: l = 0                        # 'X0' ost -> bild-links
        if sx == 0: r = RW                       # 'X4' west -> bild-rechts
        if sy == 4: t = 0                        # 'D' nord -> bild-oben
        if sy == 0: b = RH                       # 'Z' sued -> bild-unten
        x0, y0 = max(0, int(round(l))), max(0, int(round(t)))
        x1, y1 = min(RW, int(round(r))), min(RH, int(round(b)))
        w, h = x1 - x0, y1 - y0
        if w < 100 or h < 100:
            print(sec, 'ausserhalb, skip'); continue
        full = os.path.join(IW, 'sectors', sec + '.jpg')
        prev = os.path.join(IW, 'sectors', 'prev', sec + '.jpg')
        meta[sec] = [x0, y0, w, h]
        for dst, extra in ((full, ['-co', 'QUALITY=92']),
                           (prev, ['-outsize', '1600', '0', '-co', 'QUALITY=88'])):
            cmd = [GDAL, '-of', 'JPEG', '-srcwin', str(x0), str(y0), str(w), str(h),
                   *extra, os.path.join(IW, 'island_cog.tif'), dst]
            p = subprocess.run(cmd, capture_output=True, text=True)
            if p.returncode or not os.path.exists(dst):
                print(sec, 'FEHLER', p.stderr[-300:]); break
        else:
            print(sec, w, 'x', h, flush=True)

json.dump(meta, open(os.path.join(IW, 'sectors', 'sectors.json'), 'w'), indent=1)
print('fertig:', len(meta))
