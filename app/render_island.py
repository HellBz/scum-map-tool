# render_island.py — die ganze insel blockweise rendern -> eine grosse bigtiff.
#
#   python render_island.py --out island.tif
#
# ablauf pro block (2x2km): einmal laden + ~50 shots (ein prozess),
# kanten messen (paarweise offsets), selbst komponieren (gebackene alpha-kante),
# block-png zwischenspeichern. am ende: alle bloecke -> island.tif (jpeg, tiled).
# resumable: vorhandene kacheln/bloecke werden uebersprungen.
import subprocess, sys, os, math, argparse, json
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
sys.stdout.reconfigure(line_buffering=True)

CLI  = 'C:/Users/stefa/Documents/ScumStudio/bin/scumstudio.exe'
PAKS = r'G:\SteamLibrary\steamapps\common\SCUM\SCUM\Content\Paks'
HERE = os.path.dirname(os.path.abspath(__file__))

ap = argparse.ArgumentParser()
ap.add_argument('--out', default='island.tif')
ap.add_argument('--workdir', default='island_work')
ap.add_argument('--block', type=float, default=2000.0, help='Block-Kantenlaenge in m')
ap.add_argument('--size', type=int, default=2048)
ap.add_argument('--fov', type=float, default=4.0)
ap.add_argument('--alt', type=float, default=5000.0)
ap.add_argument('--overlap', type=float, default=0.15, help='Kachel-Ueberlappung (0.15 = 15%)')
ap.add_argument('--gap', type=int, default=0)
ap.add_argument('--feather', type=int, default=15)
ap.add_argument('--samples', type=int, default=4)
ap.add_argument('--hour', type=float, default=13.5)
ap.add_argument('--only', default=None, help='Nur Bloecke "bx,by;bx,by" rendern')
ap.add_argument('--shards', type=int, default=1)
ap.add_argument('--shard', type=int, default=0, help='dieser prozess macht todo[shard::shards]')
ap.add_argument('--margin', type=float, default=0.0,
                help='zusaetzlicher ring in m um die land-bbox (z.B. 2000 = 1 block)')
ap.add_argument('--preview-only', action='store_true',
                help='nur status + island_preview.png neu erzeugen, nichts rendern/assemblen')
args = ap.parse_args()

footprint_m = 2.0 * args.alt * math.tan(math.radians(args.fov / 2.0))   # ~350m @ fov4
m_per_px    = footprint_m / args.size
step_m      = footprint_m * (1.0 - args.overlap)                        # ~297m
tpb         = max(1, math.ceil(args.block / step_m)) + 1                # kacheln pro block-achse

# --- heightmap (bilinear + land-maske) ---------------------------------------
_hm = np.loadtxt(os.path.join(HERE, '..', 'heightmap_fine.csv'), delimiter=',')
_hx, _hy = np.unique(_hm[:, 0]), np.unique(_hm[:, 1])
_hz = np.full((len(_hx), len(_hy)), np.nan)
_hz[np.searchsorted(_hx, _hm[:, 0]), np.searchsorted(_hy, _hm[:, 1])] = _hm[:, 2]
def ground_h(x, y):
    gx = np.clip((x - _hx[0]) / (_hx[1] - _hx[0]), 0, len(_hx) - 1.001)
    gy = np.clip((y - _hy[0]) / (_hy[1] - _hy[0]), 0, len(_hy) - 1.001)
    i, j = int(gx), int(gy); fx, fy = gx - i, gy - j
    z = (_hz[i, j]*(1-fx)*(1-fy) + _hz[i+1, j]*fx*(1-fy)
         + _hz[i, j+1]*(1-fx)*fy + _hz[i+1, j+1]*fx*fy)
    return max(0.0, z)
def is_land(x0, y0, x1, y1):
    for x in (x0, (x0+x1)/2, x1):
        for y in (y0, (y0+y1)/2, y1):
            if ground_h(x, y) > 0: return True
    return False

# welt-grenzen = heightmap-extent. jenseits davon rendert die cli nur schwarz
# bzw. den terrain-rand ("rock") -> in compose mit meerfarbe fuellen.
# echte weltgrenzen aus dem LevelBounds-aktor (WaterSplines-dump):
# center (-1426.6, -1425.4)m, box 15250x15250m ->
#   x -9051.6 .. +6198.4 | y -9050.4 .. +6199.6  (content max y +6192 vermessen)
WX0, WX1, WY0, WY1 = -905160.0, 619840.0, -905043.0, 619956.0  # cm
SEA = np.array([32, 86, 110], np.uint8)                        # gemessene wasserfarbe
half_cm = footprint_m * 50.0                                   # kachel-halbkante in cm
mpp_cm  = m_per_px * 100.0

def fully_outside(x, y):
    """kachel-footprint komplett jenseits der welt -> nicht rendern."""
    return x+half_cm < WX0 or x-half_cm > WX1 or y+half_cm < WY0 or y-half_cm > WY1

def clip_world(t, x, y):
    """jenseits der weltgrenze: echtes gerendertes wasser (blau) behalten,
    terrain-rock/schwarz/himmel -> alpha 0 (canvas fuellt mit meerfarbe).
    orientierung im block-bild: +x welt -> links, +y welt -> oben."""
    S = t.shape[0]
    col_x = x + half_cm - np.arange(S)[None, :] * mpp_cm   # +x -> links
    row_y = y + half_cm - np.arange(S)[:, None] * mpp_cm   # +y -> oben
    outside = (col_x < WX0) | (col_x > WX1) | (row_y < WY0) | (row_y > WY1)
    b = t[..., 2]; r = t[..., 0]
    water = (b > r + 20) & (b > 60)
    t[..., 3][outside & ~water] = 0
    return t

# BLOCK-grid bleibt an der 5x5-sektor-box (-9048..+5952) geankert;
# das BILD geht bis zur echten weltgrenze (s.o.) -> bild > block-grid.
BX0, BY0 = -904800.0, -904800.0
BX1, BY1 =  595200.0,  595200.0
bcm = args.block * 100.0
nbx = math.ceil((BX1 - BX0) / bcm)
nby = math.ceil((BY1 - BY0) / bcm)
mbl = int(round(args.margin / args.block))          # ring in block-einheiten
# bild = weltgrenze + optionaler margin; block-anker bleiben identisch
IX0, IX1 = WX0 - args.margin * 100.0, WX1 + args.margin * 100.0
IY0, IY1 = WY0 - args.margin * 100.0, WY1 + args.margin * 100.0
W_px  = int((IX1 - IX0) / 100.0 / m_per_px)
H_px  = int((IY1 - IY0) / 100.0 / m_per_px)
print(f'insel-bbox {BX0/1e5:.1f}km..{BX1/1e5:.1f}km x {BY0/1e5:.1f}km..{BY1/1e5:.1f}km '
      f'+{args.margin:.0f}m rand | raster {nbx}x{nby} bloecke (+ring {mbl}) x {tpb}x{tpb} '
      f'kacheln | ziel {W_px}x{H_px}px ({m_per_px*100:.1f} cm/px)')

# welt -> bild: nach 180°-rotation laeuft +x nach links, +y nach oben.
def fmt(v): return f'{v:.3f}'.rstrip('0').rstrip('.').replace('.', ',')

xx = np.minimum(np.arange(args.size), np.arange(args.size)[::-1])
amask = (np.clip(np.minimum(xx[:, None], xx[None, :]) / args.feather, 0, 1) * 255).astype(np.uint8)

blocks_dir = os.path.join(args.workdir, 'blocks')
tiles_root = os.path.join(args.workdir, 'tiles')
os.makedirs(blocks_dir, exist_ok=True)

# --- pro block ----------------------------------------------------------------
import cv2
def block_tiles(bx, by):
    """kachel-liste (i,j,x,y,z,png) fuer block bx,by."""
    x_base = BX0 + bx * bcm
    y_base = BY0 + by * bcm
    out = []
    for j in range(tpb):
        for i in range(tpb):
            x = x_base + (i + 0.5) * step_m * 100.0
            y = y_base + (j + 0.5) * step_m * 100.0
            out.append((i, j, x, y, ground_h(x, y),
                        os.path.join(tiles_root, f'b{bx}_{by}', f'{i:03d}_{j:03d}.png')))
    return out

def valid_png(fn):
    """true wenn die kachel-png komplett lesbar ist (0-byte/abgebrochen -> neu rendern)."""
    try:
        if os.path.getsize(fn) <= 10000: return False
        with Image.open(fn) as im: im.verify()
        return True
    except Exception:
        return False

def render_block(bx, by, tiles):
    for t in tiles:
        if os.path.exists(t[5]) and not valid_png(t[5]):
            os.remove(t[5])
    missing = [t for t in tiles if not os.path.exists(t[5])]
    if not missing: return
    tdir = os.path.join(tiles_root, f'b{bx}_{by}')
    os.makedirs(tdir, exist_ok=True)
    cx = BX0 + (bx + 0.5) * bcm; cy = BY0 + (by + 0.5) * bcm
    load_r = (math.hypot(args.block, args.block) / 2 + footprint_m) * 100
    shots = os.path.join(tdir, 'shots.txt')
    # dist KONSTANT = alt: kamerahoehe ueber dem ziel == dist. ein +z hier wuerde
    # die kamera ueber hoeherem terrain hoeher stellen -> footprint waechst ->
    # kacheln bekommen unterschiedliche skala -> stitch-drift pro reihe.
    with open(shots, 'w') as f:
        for (i, j, x, y, z, fn) in missing[1:]:
            f.write(f'{x:.1f},{y:.1f},{z:.1f},{args.alt*100.0:.1f},{os.path.abspath(fn)}\n')
    i0, j0, x0, y0, z0, fn0 = missing[0]
    cmd = [CLI, 'render', 'level', PAKS,
           '--around', f'{cx:.0f},{cy:.0f},{ground_h(cx,cy):.0f}', '--radius', f'{load_r:.0f}',
           '--target', f'{x0:.0f},{y0:.0f},{z0:.0f}', '--dist', f'{args.alt*100.0:.0f}',
           '--pitch', '-89,9', '--yaw', '-90', '--fov', fmt(args.fov),
           '--size', f'{args.size}x{args.size}', '--hour', fmt(args.hour),
           '--lods', '1', '--view-distance', '150',
           '--texture-size', '1024', '--ground-texture', '4096',
           '--terrain-detail', 'gamelike', '--cull-pixels', '1',
           '--no-grid', '--samples', str(args.samples),
           '--shots', shots, '-o', os.path.abspath(fn0)]
    cmd += ['--no-shadows', '--no-atmos', '--sea']
    subprocess.run(cmd)
    still = [t for t in tiles if not valid_png(t[5])]
    if still:
        print(f'  block {bx},{by}: {len(still)} kacheln fehlen -> block uebersprungen')
        return

def measure_offsets(tiles, tdir):
    """paarweise offsets messen, dann least-squares ueber ALLE messungen in 2d.
    ein match liefert beide komponenten (horiz. match -> x-schritt + y-versatz) ->
    zeilen/spalten koppeln sich, fehler verteilen sich statt aufzusummieren."""
    S = args.size
    overlap_px = S - int(round(step_m / m_per_px))
    W = max(64, int(overlap_px * 0.75)); H = S // 2; y0 = S // 4
    med = int(round(step_m / m_per_px))
    exp = S - W - med                     # erwarteter match-ort in b
    TOL = min(overlap_px, 120)
    def load(i, j):
        f = os.path.join(tdir, f'{i:03d}_{j:03d}.png')
        return np.asarray(Image.open(f).convert('L'), np.float32) if valid_png(f) else None
    idx = {(t[0], t[1]): k for k, t in enumerate(tiles)}
    n = len(idx)
    edges = []                            # (a, b, dx, dy) = pos_b - pos_a
    for (i, j, *_r) in tiles:
        a = load(i, j)
        if a is None: continue
        for di, dj in ((1, 0), (0, 1)):
            if (i+di, j+dj) not in idx: continue
            b = load(i+di, j+dj)
            if b is None: continue
            xs = max(0, exp - TOL)
            if di:
                strip = a[y0:y0+H, S-W:]
                win = b[y0:y0+H, xs:xs+W+2*TOL]
            else:
                strip = a[S-W:, y0:y0+H]
                win = b[xs:xs+W+2*TOL, y0:y0+H]
            if win.shape[0] < strip.shape[0] or win.shape[1] < strip.shape[1]: continue
            _, conf, _, loc = cv2.minMaxLoc(cv2.matchTemplate(win, strip, cv2.TM_CCOEFF_NORMED))
            if conf < 0.5: continue
            if di:
                edges.append((idx[(i,j)], idx[(i+di,j+dj)],
                              S-W-(xs+loc[0]) + args.gap, -loc[1]))
            else:
                edges.append((idx[(i,j)], idx[(i+di,j+dj)],
                              -loc[0], S-W-(xs+loc[1]) + args.gap))
    # lsq: kanten pos_b-pos_a=d + schwacher prior aufs raster (haelt unverbundene
    # kacheln am platz) + anker auf kachel 0
    rows, rhs = [], []
    for a_i, b_i, dx, dy in edges:
        r = np.zeros(n); r[b_i] = 1.0; r[a_i] = -1.0
        rows.append(r); rhs.append((dx, dy))
    for (i, j), k in idx.items():
        r = np.zeros(n); r[k] = 0.2
        rows.append(r); rhs.append((0.2*i*med, 0.2*j*med))
    r = np.zeros(n); r[idx[(tiles[0][0], tiles[0][1])]] = 1.0
    rows.append(r); rhs.append((0.0, 0.0))
    A = np.array(rows); rhs = np.array(rhs)
    px, *_ = np.linalg.lstsq(A, rhs[:, 0], rcond=None)
    py, *_ = np.linalg.lstsq(A, rhs[:, 1], rcond=None)
    pos = {(t[0], t[1]): (int(round(px[idx[(t[0],t[1])]])),
                         int(round(py[idx[(t[0],t[1])]]))) for t in tiles}
    return pos, len(edges)

def compose_block(bx, by, tiles):
    """block-karte komponieren (alpha-over, gebackene kante) -> block-png."""
    pos, n_ok = measure_offsets(tiles, os.path.join(tiles_root, f'b{bx}_{by}'))
    # lsq-positionen koennen negativ sein -> auf min=0 normieren, sonst ragt
    # eine kachel ueber den canvas-rand und die slice-form bricht.
    mx = min(p[0] for p in pos.values()); my = min(p[1] for p in pos.values())
    pos = {k: (v[0] - mx, v[1] - my) for k, v in pos.items()}
    cw = max(p[0] for p in pos.values()) + args.size
    ch = max(p[1] for p in pos.values()) + args.size
    canvas = np.full((ch, cw, 3), SEA, np.uint8)   # jenseits der welt = meer
    for (i, j, x, y, z, fn) in tiles:
        if not valid_png(fn): continue             # jenseits-kacheln/fehlschlaege
        t = np.asarray(Image.open(fn).convert('RGBA')).astype(np.float32)
        t = np.rot90(t, 2)                       # 180°-rotation -> spiel-orientierung
        t = clip_world(t, x, y)                  # jenseits-welt -> alpha 0 -> meer
        px = (cw - args.size) - pos[(i, j)][0]
        py = (ch - args.size) - pos[(i, j)][1]
        reg = canvas[py:py+args.size, px:px+args.size].astype(np.float32)
        a = (t[..., 3:4] / 255.0)
        canvas[py:py+args.size, px:px+args.size] = \
            (t[..., :3] * a + reg * (1 - a)).astype(np.uint8)
    out = os.path.join(blocks_dir, f'{bx:02d}_{by:02d}.png')
    # atomar schreiben: temp + rename -> kein abgeschnittenes png bei abbruch
    _tmp = out + f'.tmp{args.shard}'
    Image.fromarray(canvas).save(_tmp, format='PNG')
    os.replace(_tmp, out)
    # gestufte kopien fuer den leaflet-viewer (schnelles decodieren pro zoom)
    im = Image.fromarray(canvas)
    for f, sub in ((4, 'blocks_mid'), (8, 'blocks_low')):
        d = os.path.join(args.workdir, sub); os.makedirs(d, exist_ok=True)
        im.resize((cw // f, ch // f)).save(os.path.join(d, f'{bx:02d}_{by:02d}.jpg'), quality=88)
    print(f'  block {bx},{by}: {n_ok} messungen, {cw}x{ch}px -> {out}')

# block-bild -> position im gesamtbild (bild: +x welt -> links, +y welt -> oben)
def block_anchor(bx, by):
    east_m  = BX0/100 + bx*args.block + (tpb - 0.5)*step_m + footprint_m/2
    north_m = BY0/100 + by*args.block + (tpb - 0.5)*step_m + footprint_m/2
    return (int((IX1/100 - east_m) / m_per_px),
            int((IY1/100 - north_m) / m_per_px))

def cell_bounds(bx, by):
    """nominale 1500m-zelle in insel-px. grenzen werden von beiden
    nachbar-zellen identisch gerundet -> zellen kleben nahtlos."""
    x0 = round((IX1 - (BX0 + (bx+1)*bcm)) / mpp_cm)
    x1 = round((IX1 - (BX0 + bx*bcm))     / mpp_cm)
    y0 = round((IY1 - (BY0 + (by+1)*bcm)) / mpp_cm)
    y1 = round((IY1 - (BY0 + by*bcm))     / mpp_cm)
    return x0, y0, x1, y1

def grid_rect():
    """block-grid-rechteck (-9048..+5952) in insel-px."""
    return (round((IX1 - BX1) / mpp_cm), round((IY1 - BY1) / mpp_cm),
            round((IX1 - BX0) / mpp_cm), round((IY1 - BY0) / mpp_cm))

def update_preview():
    # nur die nominale zelle pro block einkleben (ueberlapp/feder weglassen);
    # rand-bloecke fuellen zusaetzlich den rand-ring ausserhalb des grids
    # mit ihrem gerenderten ueberlapp (echtes wasser statt fuellfarbe).
    scale = 6000.0 / max(W_px, H_px)
    pw, ph = int(W_px*scale), int(H_px*scale)
    gx0, gy0, gx1, gy1 = grid_rect()
    prev = np.full((ph, pw, 3), SEA, np.uint8)
    pngs = [f for f in sorted(os.listdir(blocks_dir)) if f.endswith('.png')]
    info = {}
    for f in pngs:
        bx, by = int(f[:2]), int(f[3:5])
        img = np.asarray(Image.open(os.path.join(blocks_dir, f)))
        ax, ay = block_anchor(bx, by)
        info[f] = (ax, ay, img.shape[1], img.shape[0])
        x0, y0, x1, y1 = cell_bounds(bx, by)
        # zelle + (bei rand-bloecken) der grid-aussen liegende ueberlapp
        regs = [(x0, y0, x1, y1)]
        iw, ih = ax + img.shape[1], ay + img.shape[0]
        if bx == nbx-1: regs.append((x0-10000, ay, x0, ih))   # rand links (ost)
        if bx == 0:     regs.append((x1, ay, x1+10000, ih))   # rand rechts (west)
        if by == nby-1: regs.append((ax, y0-10000, iw, y0))   # rand oben (nord)
        if by == 0:     regs.append((ax, y1, iw, y1+10000))   # rand unten (sued)
        for (rx0, ry0, rx1, ry1) in regs:
            vx0, vx1 = max(rx0, ax, 0), min(rx1, ax + img.shape[1], W_px)
            vy0, vy1 = max(ry0, ay, 0), min(ry1, ay + img.shape[0], H_px)
            if vx1 <= vx0 or vy1 <= vy0: continue
            dx0, dy0 = int(vx0*scale), int(vy0*scale)
            dx1, dy1 = min(pw, int(vx1*scale)), min(ph, int(vy1*scale))
            if dx1 <= dx0 or dy1 <= dy0: continue
            t = cv2.resize(img[vy0-ay:vy1-ay, vx0-ax:vx1-ax], (dx1-dx0, dy1-dy0))
            prev[dy0:dy1, dx0:dx1] = t
    # pass 2: verbliebene exakte fuell-px (naht-schlitze) aus dem ueberlapp
    # irgendeines blocks fuellen; quell-px == fuellfarbe zaehlt nicht als material
    gap = (prev == SEA).all(2)
    if gap.any():
        for f in pngs:
            ax, ay, bw, bh = info[f]
            vx0, vx1 = max(ax, 0), min(ax + bw, W_px)
            vy0, vy1 = max(ay, 0), min(ay + bh, H_px)
            dx0, dy0 = int(vx0*scale), int(vy0*scale)
            dx1, dy1 = min(pw, int(vx1*scale)), min(ph, int(vy1*scale))
            if dx1 <= dx0 or dy1 <= dy0: continue
            sub = gap[dy0:dy1, dx0:dx1]
            if not sub.any(): continue
            img = np.asarray(Image.open(os.path.join(blocks_dir, f)))
            t = cv2.resize(img[vy0-ay:vy1-ay, vx0-ax:vx1-ax], (dx1-dx0, dy1-dy0))
            fill = sub & (t != SEA).any(2)
            prev[dy0:dy1, dx0:dx1][fill] = t[fill]
            gap[dy0:dy1, dx0:dx1] &= ~fill
    Image.fromarray(prev).save(os.path.join(args.workdir, 'island_preview.png'))

only = set(tuple(int(v) for v in s.split(',')) for s in args.only.split(';')) if args.only else None
todo = []
for by in range(-mbl, nby + mbl):
    for bx in range(-mbl, nbx + mbl):
        x0, y0 = BX0 + bx*bcm, BY0 + by*bcm
        # rand-bloecke immer rendern (kuesten-kontext), innere nur mit land
        inner = 0 <= bx < nbx and 0 <= by < nby
        if inner and not is_land(x0, y0, min(x0+bcm, BX1), min(y0+bcm, BY1)): continue
        todo.append((bx, by))
todo_all = todo                                   # status zeigt immer das volle grid
if only: todo = [t for t in todo if t in only]
if args.shard < args.shards:                 # shard>=shards: nur status-writer
    todo = todo[args.shard::args.shards]
print(f'{len(todo)} bloecke zu rendern (shard {args.shard}/{args.shards}, inkl. rand-ring {mbl})')

def write_status(current=None):
    done_b = set(f[:-4] for f in os.listdir(blocks_dir)
                 if f.endswith('.png') and valid_png(os.path.join(blocks_dir, f)))
    st = {'total': len(todo_all), 'nbx': nbx, 'nby': nby, 'current': current,
          'done': [f'{bx:02d}_{by:02d}' for (bx, by) in todo_all
                   if f'{bx:02d}_{by:02d}' in done_b],
          'todo': [f'{bx:02d}_{by:02d}' for (bx, by) in todo_all],
          'updated': __import__('time').strftime('%H:%M:%S')}
    # eigener current-eintrag pro shard (sonst ueberschreiben sich die 5 prozesse)
    cf = os.path.join(args.workdir, f'cur_{args.shard}.json')
    if current: json.dump({'current': current}, open(cf, 'w'))
    elif os.path.exists(cf): os.remove(cf)
    _tmp = os.path.join(args.workdir, f'status_{args.shard}.tmp')
    with open(_tmp, 'w') as f: json.dump(st, f)
    try: os.replace(_tmp, os.path.join(args.workdir, 'status.json'))
    except OSError: pass
    # layout fuer den leaflet-viewer: anker + groesse jedes block-bildes
    lay = {'w': W_px, 'h': H_px, 'm_per_px': m_per_px, 'blocks': {}}
    for f in os.listdir(blocks_dir):
        if not f.endswith('.png'): continue
        fn = os.path.join(blocks_dir, f)
        if not valid_png(fn): continue
        bx, by = int(f[:2]), int(f[3:5])
        ax, ay = block_anchor(bx, by)
        im = Image.open(fn)
        lay['blocks'][f[:-4]] = [ax, ay, im.size[0], im.size[1]]
    # alignment-korrekturen (ueberlapp-matching) wieder anwenden
    try:
        ac = json.load(open(os.path.join(args.workdir, 'align.json')))
        for k, (dx, dy) in ac.items():
            if k in lay['blocks']:
                lay['blocks'][k][0] += dx
                lay['blocks'][k][1] += dy
    except Exception:
        pass
    # zusaetzliche keys (z.B. content-crop-rect) aus der alten layout.json behalten
    try:
        old = json.load(open(os.path.join(args.workdir, 'layout.json')))
        for k, v in old.items():
            if k not in lay: lay[k] = v
    except Exception:
        pass
    _tmp = os.path.join(args.workdir, f'layout_{args.shard}.tmp')
    with open(_tmp, 'w') as f: json.dump(lay, f)
    try: os.replace(_tmp, os.path.join(args.workdir, 'layout.json'))
    except OSError: pass
write_status()

for k, (bx, by) in enumerate(todo):
    bpng = os.path.join(blocks_dir, f'{bx:02d}_{by:02d}.png')
    if os.path.exists(bpng):
        if valid_png(bpng):
            print(f'[{k+1}/{len(todo)}] block {bx},{by} vorhanden')
            continue
        os.remove(bpng)          # abgeschnittenes block-png -> neu komponieren
    print(f'[{k+1}/{len(todo)}] block {bx},{by}')
    write_status([bx, by])
    tiles = block_tiles(bx, by)
    render_block(bx, by, tiles)
    if any(not valid_png(t[5]) for t in tiles):
        print(f'  block {bx},{by}: kacheln fehlen/korrupt -> naechster lauf', flush=True)
        continue
    # gefederte alpha-kante in die kacheln backen (weiche naht beim komponieren)
    for (_, _, _, _, _, fn) in tiles:
        if not os.path.exists(fn): continue
        t = np.array(Image.open(fn).convert('RGBA'))
        if t[0, 0, 3] != 0:
            t[..., 3] = amask
            Image.fromarray(t).save(fn)
    compose_block(bx, by, tiles)
    update_preview()                          # island_work/island_preview.png
    write_status()

# --- finale bigtiff -----------------------------------------------------------
import tifffile
def assemble():
    """alle block-pngs -> island.tif (jpeg, tiled, 512er tiles, gestreamt).
    wird auf das content-rect aus layout.json gecroppt (fuell-rand weg)."""
    CH = 4096
    lx0, ly0, lx1, ly1 = 0, 0, W_px, H_px
    try:
        c = json.load(open(os.path.join(args.workdir, 'layout.json'))).get('content')
        if c and c[2] > c[0] and c[3] > c[1]:
            lx0, ly0, lx1, ly1 = c
            print(f'content-crop: {lx0},{ly0} - {lx1},{ly1}')
    except Exception:
        pass
    def bands():
        for y0 in range(ly0, ly1, CH):
            band = np.full((min(CH, ly1-y0), lx1-lx0, 3), SEA, np.uint8)
            info = {}
            for f in os.listdir(blocks_dir):
                if not f.endswith('.png'): continue
                bx, by = int(f[:2]), int(f[3:5])
                img = np.asarray(Image.open(os.path.join(blocks_dir, f)))
                ax, ay = block_anchor(bx, by)
                info[f] = (ax, ay, img.shape[1], img.shape[0])
                x0, y0c, x1, y1 = cell_bounds(bx, by)
                iw, ih = ax + img.shape[1], ay + img.shape[0]
                regs = [(x0, y0c, x1, y1)]
                if bx == nbx-1: regs.append((x0-10000, ay, x0, ih))
                if bx == 0:     regs.append((x1, ay, x1+10000, ih))
                if by == nby-1: regs.append((ax, y0c-10000, iw, y0c))
                if by == 0:     regs.append((ax, y1, iw, y1+10000))
                for (rx0, ry0c, rx1, ry1) in regs:
                    vx0, vx1 = max(rx0, ax, lx0), min(rx1, ax + img.shape[1], lx1)
                    vy0, vy1 = max(ry0c, ay, ly0), min(ry1, ay + img.shape[0], ly1)
                    cy0, cy1 = max(vy0, y0), min(vy1, y0+CH)
                    if cy1 <= cy0 or vx1 <= vx0: continue
                    band[cy0-y0:cy1-y0, vx0-lx0:vx1-lx0] = \
                        img[cy0-ay:cy1-ay, vx0-ax:vx1-ax]
            # pass 2: naht-schlitze (exakte fuellfarbe) aus ueberlapp fuellen
            gap = (band == SEA).all(2)
            if gap.any():
                for f in info:
                    ax, ay, bw, bh = info[f]
                    vx0, vx1 = max(ax, lx0), min(ax + bw, lx1)
                    vy0, vy1 = max(ay, y0), min(ay + bh, y0 + band.shape[0])
                    cy0, cy1 = max(vy0, y0), min(vy1, y0 + band.shape[0])
                    if cy1 <= cy0 or vx1 <= vx0: continue
                    sub = gap[cy0-y0:cy1-y0, vx0-lx0:vx1-lx0]
                    if not sub.any(): continue
                    img = np.asarray(Image.open(os.path.join(blocks_dir, f)))
                    src = img[cy0-ay:cy1-ay, vx0-ax:vx1-ax]
                    fill = sub & (src != SEA).any(2)
                    band[cy0-y0:cy1-y0, vx0-lx0:vx1-lx0][fill] = src[fill]
                    gap[cy0-y0:cy1-y0, vx0-lx0:vx1-lx0] &= ~fill
            yield band
    # single-page: alles in ein memmap-array -> EINE seite. tif.write pro band
    # wuerde 22 einzelne seiten erzeugen -> kein viewer kann das oeffnen.
    hh, ww = ly1 - ly0, lx1 - lx0
    raw = os.path.join(args.workdir, '_assemble.raw')
    mm = np.memmap(raw, dtype=np.uint8, mode='w+', shape=(hh, ww, 3))
    off = 0
    for band in bands():
        mm[off:off + band.shape[0]] = band
        off += band.shape[0]
        print(f'  band {off}/{hh}', flush=True)
    mm.flush()
    tifffile.imwrite(args.out, mm, bigtiff=True, tile=(512, 512),
                     compression='jpeg')
    del mm
    os.remove(raw)

existing = set(f[:-4] for f in os.listdir(blocks_dir) if f.endswith('.png'))
missing_b = [(bx, by) for (bx, by) in todo_all if f'{bx:02d}_{by:02d}' not in existing]
if args.preview_only:
    write_status()
    update_preview()
    print('preview-only fertig')
    sys.exit(0)
if missing_b:
    print(f'{len(missing_b)} bloecke fehlen noch -> bigtiff erst wenn komplett')
    update_preview()
    sys.exit(0)
if args.shard != 0:
    print('shard>0: bigtiff macht shard 0')
    sys.exit(0)
print('schreibe island.tif ...')
assemble()
print(f'fertig: {args.out}')
