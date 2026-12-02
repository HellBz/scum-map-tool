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

### Sectors — click a cell for the full-res download (~83 MB each)

| D0 | D1 | D2 | D3 | D4 |
|---|---|---|---|---|
| [![D0](docs/sectors/D0.jpg)](https://mega.nz/file/tMQ3mSha#6VKXZLq_o_yVRe_av8FVHM0CGCEzLxB_XyBDtKA9QM0) | [![D1](docs/sectors/D1.jpg)](https://mega.nz/file/kUJkTTRa#QW5zo0CXdn5N7J1MfB_jY5VdfkquqynGqf-u3VNGedE) | [![D2](docs/sectors/D2.jpg)](https://mega.nz/file/xJ4EjaDQ#fZo2io5u7vSCYHLnOVz-hOaqgsL-Zy0BVEDaddPYaI8) | [![D3](docs/sectors/D3.jpg)](https://mega.nz/file/QchilSgb#6X5jue_RgdNsdFiDZnNYWhOM34aEcmv87hAEV584mbI) | [![D4](docs/sectors/D4.jpg)](https://mega.nz/file/RUg1GYAA#zUMTNb2Pjoe6nFjzUqQCzJTUNfTvv2U4zrwr1JlL2a0) |
| C0 | C1 | C2 | C3 | C4 |
| [![C0](docs/sectors/C0.jpg)](https://mega.nz/file/NJACAQID#Ol7LN1hutx4l-lE0ClCl1O--JqM3pFNM33bhyd2iXmI) | [![C1](docs/sectors/C1.jpg)](https://mega.nz/file/0YwGTLyT#bK1eBmd9cJZaEiKr2zIPCT-4HS7x1cb4QrtxHBwEkAw) | [![C2](docs/sectors/C2.jpg)](https://mega.nz/file/xcxQRRAD#aE9ANuiOx2SsquLmam3G_jhV0ApeUp6PRoIdt0KBhEw) | [![C3](docs/sectors/C3.jpg)](https://mega.nz/file/lcgBjLzT#P_ngBc7dtQnATdoDGQwCIgnqJp6bV91TLoOF-keQ8s0) | [![C4](docs/sectors/C4.jpg)](https://mega.nz/file/tIw21TbL#rIuujMrJlMcpNPK-yIHvdlgAOp0FJh2tfIrirJnNw2w) |
| B0 | B1 | B2 | B3 | B4 |
| [![B0](docs/sectors/B0.jpg)](https://mega.nz/file/RIQXnKKY#AgJgsylrjkaQG_yurXvo2tiqSeV_z2ciWciGUCYmi5U) | [![B1](docs/sectors/B1.jpg)](https://mega.nz/file/kA5QwYQa#SgvUIAbmXMnmnU9m23tSvNt5aE8nLu-GyoA4zRJH_gw) | [![B2](docs/sectors/B2.jpg)](https://mega.nz/file/QBZyCKjD#6sXq8yW9yEA3gNQqMHDcprmP89TPsyAT-MH6_TYtGg8) | [![B3](docs/sectors/B3.jpg)](https://mega.nz/file/sQIhgKCI#tgdIppWPv8TYzxjJZLD9Hmmm7urqWD10VeIeu4-8qW4) | [![B4](docs/sectors/B4.jpg)](https://mega.nz/file/9N5gnTzD#GrxFaOjRuE8MgT7sB4ZyEsfCd6-52bZSeqoSwKQbAbk) |
| A0 | A1 | A2 | A3 | A4 |
| [![A0](docs/sectors/A0.jpg)](https://mega.nz/file/wNwxxDaB#-B0xXofM-JCImlW-cFghHEbqgOIVc_IuAfQfClBTsw0) | [![A1](docs/sectors/A1.jpg)](https://mega.nz/file/kA4iWLTZ#2IAWe74uhSK0w4ULtdgtqh04xGMEcXWZTMnlSpAMVYE) | [![A2](docs/sectors/A2.jpg)](https://mega.nz/file/lIx0FB6C#qCiTUiwurBv_8GVsJQt1d6LT1_hQaKjMpWmHnC6KJdU) | [![A3](docs/sectors/A3.jpg)](https://mega.nz/file/VNgFlCwK#xtSNq5VZ6oQrDMJEdGqvF4uDtxNihIUPV_VC0AIguoY) | [![A4](docs/sectors/A4.jpg)](https://mega.nz/file/FRY2QKYI#cqpTzbTKrioqxjGoQCwnG9ZcRfmuc6qoRaFBAXLOfPU) |
| Z0 | Z1 | Z2 | Z3 | Z4 |
| [![Z0](docs/sectors/Z0.jpg)](https://mega.nz/file/IZYFACKZ#lnFS-pKcAq5b5ew63VDtQ-WCeSAUKIpZ04LaMjWNwHU) | [![Z1](docs/sectors/Z1.jpg)](https://mega.nz/file/ZFpCzbTJ#ScjirZxrlyj0lkEfeccwirfwxn7xV4uA3FEW-HDDcB8) | [![Z2](docs/sectors/Z2.jpg)](https://mega.nz/file/tQJU2Yja#7zv0EbrLjjd-TimJH2PzyDPpwx0RB6fiq0BM3TWQM3A) | [![Z3](docs/sectors/Z3.jpg)](https://mega.nz/file/dFhTjTgJ#d2Zkkw_DQIWNj3Hvw0KsIgwrRXMROWTkqk9m6LTVEGo) | [![Z4](docs/sectors/Z4.jpg)](https://mega.nz/file/hd52BSAR#izBBGOuMvO1vJYjpAhcmiB3nlrb0p6qWLuh6hI8juy4) |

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
