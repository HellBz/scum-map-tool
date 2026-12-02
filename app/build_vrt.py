# build_vrt.py: baut eine GDAL-VRT aus den 100 block-pngs.
# jede quelle = zell-exakter ausschnitt + 2px expansion (ueberlappend ->
# keine schlitze moeglich). rand-bloecke bekommen zusaetzlich margin-quellen.
import os, json, math

HERE  = os.path.dirname(os.path.abspath(__file__))
WORK  = os.path.join(HERE, 'island_work')
BLOCK = os.path.join(WORK, 'blocks')
lay   = json.load(open(os.path.join(WORK, 'layout.json')))
LX0, LY0, LX1, LY1 = lay['content']
W, H  = LX1 - LX0, LY1 - LY0
EXP   = 2      # px expansion pro zell-kante -> ueberlapp statt schlitz

BX0, BY0 = -904800.0, -904800.0
IX1, IY1 = 619840.0, 619956.0
bcm, mpp = 150000.0, 17.0512
nbx = nby = 10

def cell_bounds(bx, by):
    x0 = round((IX1 - (BX0 + (bx+1)*bcm)) / mpp)
    x1 = round((IX1 - (BX0 + bx*bcm))     / mpp)
    y0 = round((IY1 - (BY0 + (by+1)*bcm)) / mpp)
    y1 = round((IY1 - (BY0 + by*bcm))     / mpp)
    return x0, y0, x1, y1

def src(fn, b, sx, sy, sw, sh, dx, dy, dw, dh):
    """eine quelle: ausschnitt aus block-png -> ziel-rect im content-bild."""
    return (f'    <SimpleSource>\n'
            f'      <SourceFilename relativeToVRT="1">{fn}</SourceFilename>\n'
            f'      <SourceBand>{b}</SourceBand>\n'
            f'      <SrcRect xOff="{sx}" yOff="{sy}" xSize="{sw}" ySize="{sh}"/>\n'
            f'      <DstRect xOff="{dx}" yOff="{dy}" xSize="{dw}" ySize="{dh}"/>\n'
            f'    </SimpleSource>\n')

# sammelt (src, dst) rects; erst margin-quellen, dann zellen (zellen gewinnen)
margin, cells = [], []
for f in sorted(os.listdir(BLOCK)):
    if not f.endswith('.png'): continue
    bx, by = int(f[:2]), int(f[3:5])
    ax, ay, bw, bh = lay['blocks'][f[:-4]]
    x0, y0, x1, y1 = cell_bounds(bx, by)
    regs = [(x0, y0, x1, y1, False)]
    if bx == nbx-1: regs.append((x0-10000, ay, x0,   ay+bh, True))
    if bx == 0:     regs.append((x1, ay, x1+10000, ay+bh, True))
    if by == nby-1: regs.append((ax, y0-10000, ax+bw, y0,   True))
    if by == 0:     regs.append((ax, y1, ax+bw, y1+10000,   True))
    for (rx0, ry0, rx1, ry1, is_margin) in regs:
        e = 0 if is_margin else EXP
        vx0, vx1 = max(rx0-e, ax, LX0), min(rx1+e, ax+bw, LX1)
        vy0, vy1 = max(ry0-e, ay, LY0), min(ry1+e, ay+bh, LY1)
        if vx1 <= vx0 or vy1 <= vy0: continue
        # dst = insel-koord - content-ursprung
        d = (vx0-LX0, vy0-LY0, vx1-vx0, vy1-vy0)
        s = (vx0-ax, vy0-ay, vx1-vx0, vy1-vy0)
        (margin if is_margin else cells).append((os.path.join(BLOCK, f), s, d))

out = os.path.join(WORK, 'island.vrt')
with open(out, 'w') as v:
    v.write(f'<VRTDataset rasterXSize="{W}" rasterYSize="{H}">\n')
    for band in (1, 2, 3):
        v.write(f'  <VRTRasterBand dataType="Byte" band="{band}">\n')
        for fn, s, d in margin + cells:
            v.write(src(fn, band, s[0], s[1], s[2], s[3],
                        d[0], d[1], d[2], d[3]))
        v.write('  </VRTRasterBand>\n')
    v.write('</VRTDataset>\n')
print(f'{out}: {W}x{H}, {len(cells)} zellen + {len(margin)} margin-quellen')
