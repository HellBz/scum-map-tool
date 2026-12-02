# sektor-export: ein scum-sektor (2x2 bloecke) als einzelbild.
# gleiche zell-exakte klebung + rand-ueberlapp wie assemble() in render_island.py.
#   python sector_export.py Z4            -> island_work/Z4.png + .jpg
#   python sector_export.py A0 B2 ...     (mehrere)
import json, os, sys
from PIL import Image
Image.MAX_IMAGE_PIXELS = None

WDIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'island_work')
lay  = json.load(open(os.path.join(WDIR, 'layout.json')))
W, H = lay['w'], lay['h']
MPP  = lay['m_per_px']                     # m/px
B    = -904800.0                           # raster-ursprung cm
IX1, IY1 = 619840.0, 619956.0              # bild-ost/nord-kante cm
ROW, COL = 'DCBAZ', '43210'                # sektor-buchstaben/-ziffern

def cell_px(bx, by):
    """1500m-zelle von block bx,by in insel-px (x0,y0,x1,y1)."""
    x0 = int(round((IX1/100 - (B/100 + (bx+1)*1500)) / MPP))
    x1 = int(round((IX1/100 - (B/100 +  bx   *1500)) / MPP))
    y0 = int(round((IY1/100 - (B/100 + (by+1)*1500)) / MPP))
    y1 = int(round((IY1/100 - (B/100 +  by   *1500)) / MPP))
    return x0, y0, x1, y1

def regions(bx, by, ax, ay, iw, ih):
    """klebe-regionen (insel-px): zelle + rand-ueberlapp an insel-kanten."""
    x0, y0, x1, y1 = cell_px(bx, by)
    regs = [(x0, y0, x1, y1)]
    if bx == 9: regs.append((x0-10000, ay, x0, ay+ih))   # bild-links (ost)
    if bx == 0: regs.append((x1, ay, x1+10000, ay+ih))   # bild-rechts (west)
    if by == 9: regs.append((ax, y0-10000, ax+iw, y0))   # bild-oben (nord)
    if by == 0: regs.append((ax, y1, ax+iw, y1+10000))   # bild-unten (sued)
    return regs

def export(sec):
    r, c = ROW.index(sec[0].upper()), COL.index(sec[1])
    bxs = (8 - 2*c, 9 - 2*c); bys = (8 - 2*r, 9 - 2*r)
    blocks = [(bx, by) for bx in bxs for by in bys]
    # canvas = union aller klebe-regionen
    allr = []
    for bx, by in blocks:
        ax, ay, w0, h0 = lay['blocks'][f'{bx:02d}_{by:02d}']
        allr += regions(bx, by, ax, ay, w0, h0)
    cx0 = max(0, min(r[0] for r in allr)); cy0 = max(0, min(r[1] for r in allr))
    cx1 = min(W, max(r[2] for r in allr)); cy1 = min(H, max(r[3] for r in allr))
    out = Image.new('RGB', (cx1-cx0, cy1-cy0), (32, 86, 110))
    for bx, by in blocks:
        ax, ay, w0, h0 = lay['blocks'][f'{bx:02d}_{by:02d}']
        img = Image.open(os.path.join(WDIR, 'blocks', f'{bx:02d}_{by:02d}.png'))
        for rx0, ry0, rx1, ry1 in regions(bx, by, ax, ay, img.width, img.height):
            vx0, vx1 = max(rx0, ax, cx0), min(rx1, ax+img.width,  cx1)
            vy0, vy1 = max(ry0, ay, cy0), min(ry1, ay+img.height, cy1)
            if vx1 <= vx0 or vy1 <= vy0: continue
            out.paste(img.crop((vx0-ax, vy0-ay, vx1-ax, vy1-ay)).convert('RGB'),
                      (vx0-cx0, vy0-cy0))
        img.close()
    png = os.path.join(WDIR, f'{sec.upper()}.png')
    out.save(png)
    out.save(png[:-4] + '.jpg', quality=92)
    print(f'{sec.upper()}: {out.width}x{out.height}px -> {png} (+ .jpg)')

for s in sys.argv[1:] or ['Z4']:
    export(s)
