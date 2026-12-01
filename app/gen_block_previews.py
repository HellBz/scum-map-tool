# gen_block_previews.py — blocks_mid/ (1/4) + blocks_low/ (1/8) jpgs fuer alle
# vorhandenen block-pngs erzeugen (fuer den zoombaren leaflet-viewer).
import os, sys
from PIL import Image
Image.MAX_IMAGE_PIXELS = None

HERE = os.path.dirname(os.path.abspath(__file__))
W = os.path.join(HERE, 'island_work')
blocks = os.path.join(W, 'blocks')
for sub in ('blocks_mid', 'blocks_low'):
    os.makedirs(os.path.join(W, sub), exist_ok=True)

for f in sorted(os.listdir(blocks)):
    if not f.endswith('.png'): continue
    name = f[:-4]
    todo = []
    for fac, sub in ((4, 'blocks_mid'), (8, 'blocks_low')):
        out = os.path.join(W, sub, name + '.jpg')
        if not os.path.exists(out): todo.append((fac, out))
    if not todo: continue
    im = Image.open(os.path.join(blocks, f))
    for fac, out in todo:
        im.resize((im.width // fac, im.height // fac)).save(out, quality=88)
    print(name, 'ok', flush=True)
print('fertig')
