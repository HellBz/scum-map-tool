# calib_tool.py — kachel-abstand (gap) per hand kalibrieren + psd neu exportieren.
#
#   python calib_tool.py --workdir bootcamp_tiles --nx 7 --ny 5 --out bootcamp.psd
#
# zeigt die naht zweier nachbarkacheln in 100%-zoom (horiz + vertikal),
# slider/+-tasten aendern den abstand live, "PSD export" schreibt die datei neu.
import argparse, os, sys, math
import numpy as np
from PIL import Image, ImageTk
import tkinter as tk

ap = argparse.ArgumentParser()
ap.add_argument('--workdir', required=True, help='Arbeitsordner mit png/ und shots.txt')
ap.add_argument('--nx', type=int, required=True)
ap.add_argument('--ny', type=int, required=True)
ap.add_argument('--size', type=int, default=4096)
ap.add_argument('--step', type=int, default=2772, help='Basis-Schritt in px (gemessen)')
ap.add_argument('--gap', type=int, default=2, help='Startwert extra-abstand px')
ap.add_argument('--out', default='map.psd')
ap.add_argument('--tile', default='2,1', help='kachel i,j fuer die naht-vorschau')
args = ap.parse_args()

tiles_dir = os.path.join(args.workdir, 'png')
ti, tj = [int(v) for v in args.tile.split(',')]

def load_tile(i, j):
    # wie in scum_map.py: render ist 180° verdreht -> rot90(x,2);
    # die gefederte alpha-kante ist schon im png gebacken.
    return np.rot90(np.array(Image.open(
        os.path.join(tiles_dir, f'{i:03d}_{j:03d}.png')).convert('RGBA')), 2)

# vorschau: zwei nachbarkacheln (rechts + unten) um die naht komponiert
VIEW = 900

def seam_preview(step_px):
    a = load_tile(ti, tj).astype(np.float32)
    # horiz-naht: nach der 180°-rotation liegt tile (ti+1) LINKS von tile (ti).
    out = np.zeros((args.size, args.size + step_px, 4), np.float32)
    out[:, step_px:step_px + args.size] = a
    if ti + 1 < args.nx:
        b = load_tile(ti + 1, tj).astype(np.float32)
        ov = out[:, :args.size]
        w = ov[..., 3:4] + b[..., 3:4]
        w[w == 0] = 1
        ov[..., :3] = (ov[..., :3] * ov[..., 3:4] + b[..., :3] * b[..., 3:4]) / w
        ov[..., 3] = np.maximum(ov[..., 3], b[..., 3])
        out[:, :args.size] = ov
    # naht-zone ausschneiden (mittig in y): die naht liegt bei x = args.size
    x0 = args.size - VIEW // 2
    crop = out[args.size // 2 - VIEW // 2:args.size // 2 + VIEW // 2,
               x0:x0 + VIEW]
    # transparent -> weiss
    c = crop[..., :3] * (crop[..., 3:4] / 255) + 255 * (1 - crop[..., 3:4] / 255)
    return Image.fromarray(c.astype(np.uint8))

def export_psd(step_px):
    import pytoshop
    from pytoshop import layers, enums
    canvas_w = (args.nx - 1) * step_px + args.size
    canvas_h = (args.ny - 1) * step_px + args.size
    def mk(img, top, left, name):
        ch = {k: layers.ChannelImageData(image=img[..., k]) for k in range(3)}
        ch[-1] = layers.ChannelImageData(image=img[..., 3])
        return layers.LayerRecord(top=top, left=left, bottom=top + img.shape[0],
                                  right=left + img.shape[1], name=name,
                                  channels=ch, opacity=255, visible=True)
    recs = []
    for j in range(args.ny - 1, -1, -1):
        for i in range(args.nx - 1, -1, -1):
            recs.append(mk(load_tile(i, j), (args.ny - 1 - j) * step_px,
                           (args.nx - 1 - i) * step_px, f'{i:03d}_{j:03d}'))
    psd = pytoshop.PsdFile(num_channels=3, height=canvas_h, width=canvas_w,
                           color_mode=enums.ColorMode.rgb,
                           layer_and_mask_info=layers.LayerAndMaskInfo(
                               layer_info=layers.LayerInfo(layer_records=recs)))
    with open(args.out, 'wb') as f:
        psd.write(f)

# --- GUI ---------------------------------------------------------------------
root = tk.Tk()
root.title(f'kachel-abstand kalibrieren — {os.path.basename(args.workdir)}')
state = {'step': args.step + args.gap}
lbl = tk.Label(root, font=('Consolas', 11)); lbl.pack()
cvs = tk.Label(root); cvs.pack()

def refresh():
    img = seam_preview(state['step'])
    tkimg = ImageTk.PhotoImage(img)
    cvs.configure(image=tkimg); cvs.image = tkimg
    lbl.config(text=f'schritt {state["step"]} px   '
                    f'(basis {args.step} + gap {state["step"] - args.step})   '
                    f'[<]/[>] = +-1px   shift = +-5px')

def delta(d, ev=None):
    state['step'] += d
    refresh()

def do_export():
    lbl.config(text='exportiere psd ...')
    root.update()
    export_psd(state['step'])
    lbl.config(text=f'fertig: {args.out}  schritt {state["step"]} px')
    root.update()

bar = tk.Frame(root); bar.pack(pady=6)
tk.Button(bar, text='-5', command=lambda: delta(-5)).pack(side='left')
tk.Button(bar, text='-1', command=lambda: delta(-1)).pack(side='left')
tk.Button(bar, text='+1', command=lambda: delta(1)).pack(side='left')
tk.Button(bar, text='+5', command=lambda: delta(5)).pack(side='left')
tk.Button(bar, text='PSD export', command=do_export).pack(side='left', padx=20)
root.bind('<Left>',  lambda e: delta(-5 if e.state & 1 else -1))
root.bind('<Right>', lambda e: delta(5 if e.state & 1 else 1))
refresh()
root.mainloop()
