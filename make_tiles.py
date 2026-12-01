# schneidet eine grosse PNG in eine tile-pyramide fuer leaflet (CRS.Simple).
#   python make_tiles.py <bild.png> <outdir> [--meta name=wert ...]
# erzeugt outdir/z/x/y.png + outdir/meta.json (breite, hoehe, maxzoom)
import sys, os, math, json
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
sys.stdout.reconfigure(line_buffering=True)

src, outdir = sys.argv[1], sys.argv[2]
meta_extra = dict(kv.split('=', 1) for kv in sys.argv[3:] if '=' in kv)
im = Image.open(src).convert('RGBA')
W, H = im.size
# zoom 0: bild passt in eine 256er-kachel -> zoomstufen bis native aufloesung
max_zoom = max(0, math.ceil(math.log2(max(W, H) / 256)))
os.makedirs(outdir, exist_ok=True)

for z in range(max_zoom + 1):
    scale = 2 ** (z - max_zoom)             # z=max_zoom -> 1:1
    w = max(1, round(W * scale)); h = max(1, round(H * scale))
    layer = im.resize((w, h), Image.LANCZOS) if scale != 1 else im
    nx = math.ceil(w / 256); ny = math.ceil(h / 256)
    for x in range(nx):
        for y in range(ny):
            t = Image.new('RGBA', (256, 256), (0, 0, 0, 0))
            t.paste(layer.crop((x*256, y*256, min((x+1)*256, w), min((y+1)*256, h))), (0, 0))
            os.makedirs(f'{outdir}/{z}/{x}', exist_ok=True)
            t.save(f'{outdir}/{z}/{x}/{y}.png')
    print(f'z{z}: {w}x{h} -> {nx}x{ny} tiles')

def num(v):
    try: return float(v)
    except ValueError: return v
meta = {'width': W, 'height': H, 'maxzoom': max_zoom, 'tiles': True,
        **{k: num(v) for k, v in meta_extra.items()}}
json.dump(meta, open(f'{outdir}/meta.json', 'w'), indent=1)
print('meta:', meta)
