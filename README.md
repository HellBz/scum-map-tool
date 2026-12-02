# scum-map-tool

High-resolution screenshot tool for the entire SCUM island map.

Renders the full 15x15 km game world as a tile mosaic (17.1 cm/px,
~88,000 x 88,000 px output) through a **patched ScumStudio CLI** —
with automatic drift correction, world-anchored compositing and a
live status page.

## Quick start

```
start.bat        :: server + 5 render shards + browser
start.bat 8      :: with 8 shards
```

Status page:  http://localhost:27721/island  (grid + live map, click = force-load)
Zoom viewer:  http://localhost:27721/insel
Sector grid:  http://localhost:27721/sectors

## Map preview

[![island](docs/island_preview.jpg)](https://hellbz.github.io/scum-map-tool/)

Full resolution files are hosted on
[MEGA](https://mega.nz/file/oUhDnbqD#GhmAWPIG4njPyHXmHq7YGX9PfZWcCLZ1rP8fy__YMsM):
25 sector JPGs (~17.6k px each), the 30k `island.jpg` and the 3 GB
`island_cog.tif` — all linked per sector on the
[map page](https://hellbz.github.io/scum-map-tool/).

## Layout

```
scum-map-tool/
+-- start.bat              <- entry point (double-click)
+-- config.json            <- SCUM install paths (env > json > auto-detect)
+-- app/                   <- the tools
|   +-- config.py          central path resolution
|   +-- render_island.py   main pipeline: blocks -> island.tif (--shard i/n, --only)
|   +-- map_server.py      HTTP :27721 — /island status, /insel leaflet, /force queue
|   +-- export_sectors.py  cut the 25 sector maps (Z4..D0) from block PNGs
|   +-- make_tiles.py      PNG -> leaflet tile pyramid (CRS.Simple)
|   +-- gen_block_previews.py   blocks_mid/ + blocks_low/ JPEGs
|   +-- scum_map.py        single-area render + enblend stitch
|   +-- calib_tool.py      manual tile-gap calibration (tkinter)
|   +-- render_grid.py     minimal early grid renderer (reference)
|   +-- data/heightmap_fine.csv   terrain heights (camera alt + land mask)
|   +-- island_work/       <- workdir (created at runtime; tiles/, blocks/, logs)
+-- bin/                   <- patched scumstudio.exe + DLLs (win-x64)
+-- scumstudio/            <- patched ScumStudio source (MIT, (c) ALLAWI)
|                            see scumstudio/PATCHES.md for our changes
|                            upstream: github.com/ALLAWI32/SCUM-Modding-Studio
+-- requirements.txt       pillow numpy opencv-python tifffile
```

## How it works

- **Renderer**: `bin/scumstudio.exe` (patched ScumStudio fork) with a
  `--shots` batch mode — load levels once, ~50 screenshots per process.
  Flags: `--sea`, `--no-atmos`, `--no-shadows`, constant camera distance,
  `--pitch -89.9`, `--yaw -90`.
- **Stitching**: tiles measured pairwise via `cv2.matchTemplate`
  (bounded search window) + least-squares fit — no drift. 15px alpha
  feather, ~15 % overlap.
- **World bounds**: -9048 m .. +5952 m on both axes (5x5 sectors of 3 km,
  measured from the landscape sublevel dumps). Real rendered water beyond
  the edge is kept, terrain artifacts are masked out.
- **Robust**: PNG verification, atomic writes, resumable (existing
  valid tiles/blocks are skipped).

## Configuration

`config.json` at repo root — precedence: **env var > config.json > auto-detect**
(auto-detect scans the Steam library folders for the SCUM paks):

```json
{ "scum_paks": "G:\\...\\SCUM\\Content\\Paks",
  "scum_cli":  "bin/scumstudio.exe",
  "enblend":   "C:/Program Files/Hugin/bin/enblend.exe" }
```

| env var    | overrides   |
|------------|-------------|
| `SCUM_CLI` | `scum_cli`  |
| `SCUM_PAKS`| `scum_paks` |
| `ENBLEND`  | `enblend`   |

## Requirements

- SCUM installed (game paks)
- `pip install -r requirements.txt`
- ~4 GB RAM per parallel shard
- .NET 8 SDK only if you want to rebuild `scumstudio/` -> `bin/`

## Credits & licence

- **scum-map-tool** itself: MIT, (c) HellBz (see `LICENSE`).
- **[ScumStudio](https://github.com/ALLAWI32/SCUM-Modding-Studio)** by
  [ALLAWI](https://github.com/ALLAWI32) — MIT. Bundled as source in
  `scumstudio/` (original `LICENSE` included) and compiled in `bin/`
  (`bin/LICENSE` + `bin/THIRD-PARTY-NOTICES.md`). Our additions
  (`--shots` batch mode, `--sea`, `--no-atmos`) are documented in
  `scumstudio/PATCHES.md`.
- Optional: [Hugin/enblend](https://hugin.sourceforge.io/) for the legacy
  `scum_map.py` stitch path.
- SCUM © Gamepires / Jagex — this tool only renders data from your local
  game install, no game assets are redistributed.
