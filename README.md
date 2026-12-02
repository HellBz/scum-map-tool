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

[![island](docs/island_preview.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/island.jpg)

The 25 sectors (2x2 blocks each, ~17.6k–19k px JPEG, ~83 MB) —
previews below link to the full-resolution files in
[release map-v1](https://github.com/HellBz/scum-map-tool/releases/tag/map-v1):

| | | | | |
|---|---|---|---|---|
| [![D0](docs/sectors/D0.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/D0.jpg) | [![D1](docs/sectors/D1.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/D1.jpg) | [![D2](docs/sectors/D2.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/D2.jpg) | [![D3](docs/sectors/D3.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/D3.jpg) | [![D4](docs/sectors/D4.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/D4.jpg) |
| [![C0](docs/sectors/C0.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/C0.jpg) | [![C1](docs/sectors/C1.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/C1.jpg) | [![C2](docs/sectors/C2.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/C2.jpg) | [![C3](docs/sectors/C3.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/C3.jpg) | [![C4](docs/sectors/C4.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/C4.jpg) |
| [![B0](docs/sectors/B0.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/B0.jpg) | [![B1](docs/sectors/B1.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/B1.jpg) | [![B2](docs/sectors/B2.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/B2.jpg) | [![B3](docs/sectors/B3.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/B3.jpg) | [![B4](docs/sectors/B4.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/B4.jpg) |
| [![A0](docs/sectors/A0.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/A0.jpg) | [![A1](docs/sectors/A1.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/A1.jpg) | [![A2](docs/sectors/A2.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/A2.jpg) | [![A3](docs/sectors/A3.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/A3.jpg) | [![A4](docs/sectors/A4.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/A4.jpg) |
| [![Z0](docs/sectors/Z0.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/Z0.jpg) | [![Z1](docs/sectors/Z1.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/Z1.jpg) | [![Z2](docs/sectors/Z2.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/Z2.jpg) | [![Z3](docs/sectors/Z3.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/Z3.jpg) | [![Z4](docs/sectors/Z4.jpg)](https://github.com/HellBz/scum-map-tool/releases/download/map-v1/Z4.jpg) |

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
