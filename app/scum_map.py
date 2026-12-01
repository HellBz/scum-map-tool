# SCUM-Map-Tool: raster-render + enblend-stitch in einem Befehl.
#
#   python scum_map.py --cx 412490 --cy 107740 --w 500 --h 350
#   python scum_map.py --cx X --cy Y --w M --h M --out karte.png [optionen]
#
# Optionen: --size 4096  --fov 10  --dist 1000(m)  --step 120(m)  --samples 4
#           --hour 13.5  --yaw -90  --no-shadows (default)  --shadows (an)
#           --atmos (nebel an)  --no-instances (baeume weg)  --keep-tiles
import subprocess, sys, os, math, argparse, json, shutil
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
sys.stdout.reconfigure(line_buffering=True)

HERE    = os.path.dirname(os.path.abspath(__file__))
CLI     = os.environ.get('SCUM_CLI', os.path.join(HERE, '..', 'bin', 'scumstudio.exe'))
ENBLEND = os.environ.get('ENBLEND', 'C:/Program Files/Hugin/bin/enblend.exe')
PAKS    = os.environ.get('SCUM_PAKS', r'G:\SteamLibrary\steamapps\common\SCUM\SCUM\Content\Paks')

ap = argparse.ArgumentParser(description='SCUM Insel-Map: ortho-artige Kachel-Renders + enblend Stitch')
ap.add_argument('--cx', type=float, required=True, help='Zentrum X in cm (UE)')
ap.add_argument('--cy', type=float, required=True, help='Zentrum Y in cm (UE)')
ap.add_argument('--w',  type=float, required=True, help='Gebiet Breite in Metern')
ap.add_argument('--h',  type=float, required=True, help='Gebiet Hoehe in Metern')
ap.add_argument('--out', default='map.png', help='Ausgabedatei')
ap.add_argument('--size', type=int, default=4096, help='Kachel-Aufloesung (px)')
ap.add_argument('--fov', type=float, default=2.0, help='Kamera-FOV Grad')
ap.add_argument('--alt', type=float, default=5000.0, help='Kamera-Hoehe ueber lokalem Grund in Metern')
ap.add_argument('--step', type=float, default=None, help='Kachelschritt in Metern (default: 0.7*footprint)')
ap.add_argument('--gap', type=int, default=2, help='Extra-Pixel zusaetzlich zum schritt (default 2)')
ap.add_argument('--feather', type=int, default=15, help='Alpha-Weichkante in px (default 15)')
ap.add_argument('--samples', type=int, default=4)
ap.add_argument('--hour', type=float, default=13.5)
ap.add_argument('--pitch', type=float, default=-89.9, help='-90 ist degeneriert (zoomt raus); -89.9 => dy<1px')
ap.add_argument('--yaw', type=float, default=-90.0, help='-90 => +x links, +y oben')
ap.add_argument('--shadows', action='store_true', help='Schatten zeichnen')
ap.add_argument('--atmos', action='store_true', help='Nebel/Haze zeichnen')
ap.add_argument('--no-instances', action='store_true', help='Foliage/Baeume ausblenden')
ap.add_argument('--radius', type=float, default=15000, help='Laderadius pro Kachel (cm)')
ap.add_argument('--keep-tiles', action='store_true', help='PNG-Kacheln behalten')
ap.add_argument('--psd', action='store_true', help='Kacheln als PSD-Layer ausgeben (statt enblend)')
ap.add_argument('--workdir', default=None, help='Arbeitsordner (default: <out>_tiles)')
args = ap.parse_args()

# --- Kachel-Geometrie -------------------------------------------------------
# footprint (m) = 2 * alt * tan(fov/2);  alt = kamerahoehe ueber LOKALEM grund!
# (hoehe ueber z=0 waere falsch: terrain liegt bei +h, footprint schrumpft um h/alt)
footprint_m = 2.0 * args.alt * math.tan(math.radians(args.fov / 2.0))
m_per_px    = footprint_m / args.size
step_m      = args.step if args.step else round(footprint_m * 0.7)
nx          = max(1, math.ceil(args.w / step_m))
ny          = max(1, math.ceil(args.h / step_m))
work        = args.workdir or (os.path.splitext(args.out)[0] + '_tiles')
tiles_dir   = os.path.join(work, 'png')
os.makedirs(tiles_dir, exist_ok=True)

# --- bodenhoehe aus der insel-heightmap (5km-raster, bilinear) ---------------
import numpy as np
_hm = np.loadtxt(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'data', 'heightmap_fine.csv'), delimiter=',')
_hx, _hy = np.unique(_hm[:, 0]), np.unique(_hm[:, 1])
_hz = np.full((len(_hx), len(_hy)), np.nan)
_xi = np.searchsorted(_hx, _hm[:, 0]); _yi = np.searchsorted(_hy, _hm[:, 1])
_hz[_xi, _yi] = _hm[:, 2]                   # doppelte zeilen: letzter wert gewinnt
def ground_h(x, y):
    # bilinear auf dem 5km-gitter, z in cm
    gx = np.clip((x - _hx[0]) / (_hx[1] - _hx[0]), 0, len(_hx) - 1.001)
    gy = np.clip((y - _hy[0]) / (_hy[1] - _hy[0]), 0, len(_hy) - 1.001)
    i, j = int(gx), int(gy); fx, fy = gx - i, gy - j
    z = (_hz[i, j] * (1 - fx) * (1 - fy) + _hz[i + 1, j] * fx * (1 - fy)
         + _hz[i, j + 1] * (1 - fx) * fy + _hz[i + 1, j + 1] * fx * fy)
    return max(0.0, z)                      # meeresspiegel nie unter 0

print(f'footprint {footprint_m:.0f} m  |  {m_per_px*100:.1f} cm/px  |  '
      f'schritt {step_m} m  |  raster {nx}x{ny} = {nx*ny} kacheln')

# Bild<->Welt (yaw -90, vermessen conf 0.96): +x welt -> rechts, +y welt -> unten.
# Kachel (i,j): i laueft nach Osten(+x), j nach Norden(+y) im Weltgitter.
def fmt(v):
    # de-locale: '89.9'->899 (punkt=tausender), '89,9'->89.9 (komma=dezimal)
    return f'{v:.3f}'.rstrip('0').rstrip('.').replace('.', ',')

def tile_center(i, j):
    x = args.cx + (i - (nx - 1) / 2.0) * step_m * 100.0
    y = args.cy + (j - (ny - 1) / 2.0) * step_m * 100.0
    return x, y, ground_h(x, y)

# --- 1) Render: EIN prozess, einmal laden, alle kacheln per --shots ---------
# (vorher ~15s laden pro kachel; jetzt ~12s einmalig + ~1-2s render pro kachel)
tiles = []
for j in range(ny):
    for i in range(nx):
        x, y, z = tile_center(i, j)
        tiles.append((i, j, x, y, z,
                      os.path.abspath(os.path.join(tiles_dir, f'{i:03d}_{j:03d}.png'))))

missing = [t for t in tiles if not os.path.exists(t[5])]
skipped = len(tiles) - len(missing)
if missing:
    # laderadius muss das ganze gitter decken (einmal laden fuer alle kacheln)
    load_r = max(args.radius, (math.hypot(args.w, args.h) / 2 + footprint_m) * 100)
    shots_path = os.path.abspath(os.path.join(work, 'shots.txt'))
    # shots.txt ist invariant-culture geparst -> punkte ok, kein locale-trap.
    # dist konstant = alt (kamerahoehe ueber ziel == dist). +z wuerde die kamera
    # ueber hoeherem terrain anheben -> unterschiedliche kachelskala -> drift.
    with open(shots_path, 'w') as f:
        for (i, j, x, y, z, fn) in missing[1:]:
            f.write(f'{x:.1f},{y:.1f},{z:.1f},{args.alt * 100.0:.1f},{fn}\n')
    i0, j0, x0, y0, z0, fn0 = missing[0]
    cmd = [CLI, 'render', 'level', PAKS,
           '--around', f'{args.cx:.0f},{args.cy:.0f},{ground_h(args.cx, args.cy):.0f}',
           '--radius', f'{load_r:.0f}',
           '--target', f'{x0:.0f},{y0:.0f},{z0:.0f}', '--dist', f'{args.alt * 100.0:.0f}',
           '--pitch', fmt(args.pitch), '--yaw', fmt(args.yaw), '--fov', fmt(args.fov),
           '--size', f'{args.size}x{args.size}', '--hour', fmt(args.hour),
           '--lods', '1', '--view-distance', '150',
           '--texture-size', '1024', '--ground-texture', '4096',
           '--terrain-detail', 'gamelike', '--cull-pixels', '1',
           '--no-grid', '--samples', str(args.samples),
           '--shots', shots_path, '-o', fn0]
    if not args.shadows: cmd.append('--no-shadows')
    if not args.atmos:   cmd.append('--no-atmos')
    if args.no_instances: cmd.append('--no-instances')
    subprocess.run(cmd)
    still_missing = [t for t in tiles if not os.path.exists(t[5])]
    if still_missing:
        print(f'FAIL: {len(still_missing)} kacheln fehlen '
              f'(z.b. {still_missing[0][0]},{still_missing[0][1]})')
        sys.exit(1)
    print(f'render: {len(missing)} neu, {skipped} vorhanden')
else:
    print(f'render: 0 neu, {skipped} vorhanden')

# --- 1c) gefederte alpha-kante einmalig in die kachel-pngs backen ------------
# (rand laeuft transparent aus -> stitch/psd legen nur noch positionen fest)
import cv2
S = args.size
_fe = args.feather                                # nur die letzten ~15px: haertekante weich,
                                                  # breite feder = doppelbilder in der overlap
_xx = np.minimum(np.arange(S), np.arange(S)[::-1])
_edge = np.minimum(_xx[:, None], _xx[None, :])            # distanz zum rand (px)
_amask = (np.clip(_edge / _fe, 0.0, 1.0) * 255).astype(np.uint8)
for (_, _, _, _, _, fn) in tiles:
    t = np.array(Image.open(fn).convert('RGBA'))
    if t[0, 0, 3] != 0:                                   # ecke=0 -> schon gebacken
        t[..., 3] = _amask
        Image.fromarray(t).save(fn)
print(f'alpha-kante {_fe}px in {len(tiles)} kacheln gebacken')

# --- 1b) massstab messen: schritt in px zwischen zwei nachbarkacheln ---------
# (die fov/dist-formel weicht ab; phase-correlation auf den renders ist exakt)
def measure_step_px():
    # template-match: linker streifen von a im bild b finden (b = ost-nachbar).
    # overlap = footprint - step (~19%) -> streifen 25% breit, mittig in y.
    import cv2
    def load(i, j):
        f = os.path.join(tiles_dir, f'{i:03d}_{j:03d}.png')
        if not os.path.exists(f): return None
        return np.asarray(Image.open(f).convert('L'), np.float32)
    S = args.size
    overlap_px = S - int(round(step_m / m_per_px))
    W = max(64, min(S // 4, int(overlap_px * 0.75)))   # streifen bleibt in der overlap
    H = S // 2; y0 = S // 4
    # suche nur um die erwartete position: ein monotoner streifen darf nicht
    # irgendwo in der bildmitte matchen (sonst kumulativer drift pro reihe)
    exp_loc = S - W - int(round(step_m / m_per_px))
    TOL = min(overlap_px, 120)
    probes = [((i,j),(i+1,j)) for j in range(ny) for i in range(nx-1)] + \
             [((i,j),(i,j+1)) for j in range(ny-1) for i in range(nx)]
    out = []
    hsteps, vsteps = {}, {}
    for (ai,aj),(bi,bj) in probes:
        a, b = load(ai,aj), load(bi,bj)
        if a is None or b is None: continue
        horiz = bi > ai          # b = ost/sued-nachbar; a's rechter/unterer rand steckt in b
        if horiz:
            strip = a[y0:y0+H, S-W:]
            xs = max(0, exp_loc - TOL)
            win = b[y0:y0+H, xs:xs+W+2*TOL]
            if win.shape[1] < W or win.shape[0] < H: continue
        else:
            strip = a[S-W:, y0:y0+H]
            xs = max(0, exp_loc - TOL)
            win = b[xs:xs+W+2*TOL, y0:y0+H]
            if win.shape[0] < W or win.shape[1] < H: continue
        r = cv2.matchTemplate(win, strip, cv2.TM_CCOEFF_NORMED)
        _, conf, _, loc = cv2.minMaxLoc(r)
        if conf < 0.5: continue
        step = (S - W - (xs + loc[0])) if horiz else (S - W - (xs + loc[1]))
        out.append((conf, abs(step)))
        (hsteps if horiz else vsteps)[(ai, aj)] = abs(step)
    if not out: return None
    out.sort(key=lambda t: -t[0])
    med = sorted(v for _, v in out)[len(out)//2]
    print(f'step-proben: {len(out)}/{len(probes)} ok, median {med}px, best conf {out[0][0]:.2f}')
    return med, hsteps, vsteps

import numpy as np
# formel ~2863px; gemessen ~2801px (terrain-hoehe im kachelfeld streut).
# pro kachelpaar der eigene vermessene schritt; fehlende paare -> median.
step_px = int(round(step_m / m_per_px))
res = measure_step_px()
hsteps, vsteps = {}, {}
if res:
    meas, hsteps, vsteps = res
    if step_px * 0.7 < meas < step_px * 1.3:
        step_px = int(meas)
        print(f'gemessener schritt {step_px}px (paarweise genau)')
    else:
        hsteps, vsteps = {}, {}
        print('messung unbrauchbar, nutze formel-wert', step_px)
else:
    print('messung unbrauchbar, nutze formel-wert', step_px)

# kumulative offsets: xoff[j][i] = abstand kachel (0,j)->(i,j) in x
xoff = [[0] * nx for _ in range(ny)]
yoff = [[0] * nx for _ in range(ny)]
for j in range(ny):
    for i in range(nx - 1):
        xoff[j][i + 1] = xoff[j][i] + hsteps.get((i, j), step_px) + args.gap
for i in range(nx):
    for j in range(ny - 1):
        yoff[j + 1][i] = yoff[j][i] + vsteps.get((i, j), step_px) + args.gap
m_per_px = step_m / step_px
print(f'platzierung ~{step_px}px paarweise  ({m_per_px*100:.2f} cm/px)')

# kachel-positionen (nach 180°-rotation: i hoch -> links, j hoch -> oben)
pos = {}                                        # (i,j) -> (px,py) in der karte
for j in range(ny):
    for i in range(nx):
        pos[(i, j)] = (xoff[j][i], yoff[j][i])
canvas_w = max(p[0] for p in pos.values()) + args.size
canvas_h = max(p[1] for p in pos.values()) + args.size

# --- 2) Positionierte TIFFs fuer enblend ------------------------------------
# Leinwand: (nx-1)*step + footprint breit; +x welt -> rechts, +y welt -> unten.
enb_dir = os.path.join(work, f'tiff_{step_px}')
os.makedirs(enb_dir, exist_ok=True)
print(f'canvas {canvas_w}x{canvas_h} px  ({canvas_w*m_per_px:.0f} x {canvas_h*m_per_px:.0f} m)')

# --- 2b) optional: psd mit allen kacheln als ebenen ---------------------------
if args.psd:
    import numpy as np, pytoshop, cv2
    from pytoshop import layers, enums
    def _mk_layer(img, top, left, name):
        ch = {i: layers.ChannelImageData(image=img[..., i]) for i in range(3)}
        ch[-1] = layers.ChannelImageData(image=img[..., 3])
        return layers.LayerRecord(top=top, left=left, bottom=top + img.shape[0],
                                  right=left + img.shape[1], name=name,
                                  channels=ch, opacity=255, visible=True)
    recs = []
    for j in range(ny - 1, -1, -1):            # layer-order: hinten zuerst
        for i in range(nx - 1, -1, -1):
            src = os.path.join(tiles_dir, f'{i:03d}_{j:03d}.png')
            tile = np.rot90(np.array(Image.open(src).convert('RGBA')), 2)
            px = (canvas_w - args.size) - pos[(i, j)][0]
            py = (canvas_h - args.size) - pos[(i, j)][1]
            recs.append(_mk_layer(tile, py, px, f'{i:03d}_{j:03d}'))
            print(f'layer {i},{j} @ {px},{py}')
    li = layers.LayerInfo(layer_records=recs)
    lm = layers.LayerAndMaskInfo(layer_info=li)
    psd = pytoshop.PsdFile(num_channels=3, height=canvas_h, width=canvas_w,
                           color_mode=enums.ColorMode.rgb, layer_and_mask_info=lm)
    out_psd = os.path.splitext(args.out)[0] + '.psd'
    with open(out_psd, 'wb') as f: psd.write(f)
    print(f'fertig: {out_psd}  ({canvas_w}x{canvas_h}, {len(recs)} ebenen)')
    sys.exit(0)                               # psd statt stitch -> hier fertig

import numpy as np, tifffile
# die gefederte alpha-kante steckt schon in den kachel-pngs (schritt 1c)
for j in range(ny):
    for i in range(nx):
        src = os.path.join(tiles_dir, f'{i:03d}_{j:03d}.png')
        dst = os.path.join(enb_dir,  f't_{i:03d}_{j:03d}.tif')
        if os.path.exists(dst): continue
        tile = np.array(Image.open(src).convert('RGBA'))
        tile = np.rot90(tile, 2)                # render ist 180° verdreht vs. spiel-karte
        px = (canvas_w - args.size) - pos[(i, j)][0]   # nach rotation: +x welt -> links
        py = (canvas_h - args.size) - pos[(i, j)][1]   #                    +y welt -> oben
        canvas = np.zeros((canvas_h, canvas_w, 4), np.uint8)
        canvas[py:py+args.size, px:px+args.size] = tile
        tifffile.imwrite(dst, canvas, compression='deflate')
print('tiffs positioniert')

# --- 3) enblend --------------------------------------------------------------
# position steckt in den tiff-tags (XPosition/YPosition), -f setzt nur die leinwand
tif = os.path.abspath(os.path.join(work, 'stitched.tif'))
cmd = [ENBLEND, '-o', tif, '--fine-mask'] + \
      sorted('./' + f for f in os.listdir(enb_dir) if f.endswith('.tif'))
r = subprocess.run(cmd, cwd=enb_dir, capture_output=True, text=True)
print(r.stdout[-300:] or r.stderr[-300:])
if not os.path.exists(tif):
    print('enblend fehlgeschlagen'); sys.exit(1)

img = Image.open(tif).convert('RGB')
# alpah=0 (ungueltig) -> schwarz
img.save(args.out)
print(f'fertig: {args.out}  {img.size}')
if not args.keep_tiles:
    shutil.rmtree(tiles_dir, ignore_errors=True)
