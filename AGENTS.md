# AGENTS.md — SCUM Map Tool

Everything an agent needs to work on this repo without re-discovering
the pipeline. Read this first.

## TL;DR

- Renders the entire SCUM island (15x15 km) as a screenshot mosaic:
  **17.05 cm/px**, final map **89,580 x 89,579 px**.
- Working tree lives in `D:\GIT\scum-map-tool\work\` (gitignored, ~124 GB
  data: tiles/blocks/sectors/COG + island.psb). The `.py` tools exist in
  two places: `work\*.py` (flat, runnable copy) and `app\*.py` (publish
  copy in the repo layout). **Edit `app\` and sync to `work\`** — or vice
  versa, but keep them identical.
- Finished artifacts are NOT in the repo: ~3 GB of sector JPGs +
  `island_cog.tif` live on **MEGA** (links in `docs/index.html` `LINKS{}`).

## Entry point

```
start.bat        :: map_server.py + 5 render shards + opens browser
start.bat 8      :: with 8 shards
```

Server: `python app/map_server.py` -> http://localhost:27721
(Windows: run from `work\`; GDAL tools need full path
`C:\Program Files\GDAL\gdal_translate.exe`.)

## The pipeline — 4 levels, bottom-up

| Level   | Where (in `island_work/`)     | Count  | Size        | Built by |
|---------|-------------------------------|--------|-------------|----------|
| Tiles   | `tiles\bX_Y\*.png`            | ~4,900 | 2048 px     | `bin/scumstudio.exe --shots` (renderer inside game) |
| Blocks  | `blocks\*.png`                | 100    | ~8,850² px  | `render_island.py` (compose_block) |
| Sectors | `sectors\*.jpg` (+ `prev\`)   | 25     | ~17.6k² px  | `export_sector_images.py` |
| Island  | `island_cog.tif` / `island.jpg`| 1     | 89.6k² px   | `build_vrt.py` -> `gdal_translate -of COG` |

Render run: `render_island.py --shard i/n` spawns the patched
`scumstudio.exe`, which loads each landscape sublevel once and dumps
~50 top-down screenshots (5000 m alt, 4 deg fov, `--pitch -89.9`,
`--yaw -90`, `--sea --no-atmos --no-shadows`).

## Key files (`app/`)

- `config.py` — path resolution: **env > config.json > auto-detect**
  (env `SCUM_CLI`, `SCUM_PAKS`, `ENBLEND`; auto-detect scans Steam libs)
- `render_island.py` — main pipeline: shoot tiles -> compose blocks ->
  `layout.json` (block anchors, world grid, `content` crop rect)
- `align_blocks.py` — measures block pairs with cv2.matchTemplate,
  least-squares fit -> `align.json` corrections (bounded search window,
  no drift). Blocks with big corrections sit at the north edge (b*_9)
- `build_vrt.py` — writes `island.vrt` (all 100 block PNGs + anchors)
- `export_sector_images.py` — cuts sectors from `island_cog.tif` via
  `gdal_translate -srcwin`. Re-export one: `python app/export_sector_images.py B2`
  Also writes 1600 px previews (`sectors\prev\`) + `sectors.json` meta
- `map_server.py` — all pages + APIs (see routes below)
- `scum_map.py` — LEGACY single-area renderer (4.3 cm/px detail path,
  enblend-based). Not used for the island pipeline.
- `calib_tool.py` — tkinter GUI to manually calibrate tile gaps

## Server routes (map_server.py :27721)

```
/                -> block status grid (10x10)
/island          -> island view + sector overlay, click block = force-load
/insel           -> leaflet zoom viewer (tiles/ pyramid)
/sectors         -> 25-sector gallery (5x5, D->Z top, 0->4 left)
/api/ilayout     -> layout.json (world grid, content rect)
/island_status   -> progress JSON
/sectors_status  -> sector meta JSON
/force?b=NN      -> queue a block re-render
/procs /kill /start -> shard process control
/api/maps|meta|img|render|job -> scumstudio map render API
```

## Geometry facts (do NOT recompute)

- **17.05 cm/px = 5.86 px/m** (5000 m alt, 4 deg fov, 2048 px tiles).
- World bounds (level dumps): **-9048 m .. +5952 m** both axes.
- `layout.json` → `content` = crop rect in island px. Current:
  `[0, 0, 89580, 89579]` = world-bounds box. Top/left sea margin was
  cut deliberately (the ~350 m rendered ring outside bounds, ends at
  the water color-change line = world edge). Right/bottom keep real
  land rendered past the bounds — do NOT crop it away.
- Sector grid cells end at 5952 m but bounds reach 6198 m → edge
  sectors (D-row, 0-column) are extended to the content-rect edge
  (~250 m more). `export_sector_images.py` does this — keep it.
- Sector order on `/sectors` and the docs page: **D→Z rows, 0→4 cols**
  (c3 loop counts 4..0). "Z" is the southern row (as in-game).

## Publishing flow (current state)

- GitHub repo (public): `github.com/HellBz/scum-map-tool`, `main`.
  Commit style: short lowercase messages, author HellBz <stefa@hellbz.de>.
- `docs/` = GitHub Pages → `https://hellbz.github.io/scum-map-tool/`
  - `docs/sectors/*.jpg` = 400 px thumbs (re-encoded q70)
  - `docs/island_preview.jpg` = 1200 px
  - `docs/index.html` = overview + sector mosaic; each tile opens a
    confirm dialog -> its MEGA link (`LINKS{}` map, one per sector).
  - NO release, NO zoom viewer, NO big binaries in the repo — by design.
- MEGA (`C:\Users\stefa\Documents\MEGA` = sync folder): 25 sector JPGs,
  `island.jpg` (30k), `island_cog.tif` (3 GB). Links are per-file
  `mega.nz/file/...`, wired into `docs/index.html`.
- Landing page repo: `HellBz.github.io` (separate repo, temp clone at
  `%TEMP%\hellbz-pages`) — lists only own repos (filters `fork`).

## Gotchas learned the hard way

- **Killing a background gdal/python process can kill map_server too**
  (shared process group). If pages 404: restart `python app/map_server.py`.
- Sector images MUST be re-exported after ANY `content`/`layout.json`
  change — offsets live in `sectors.json`; a stale batch once produced
  a ~2097 px shifted crop looking like a stitching bug. It wasn't.
- `clip_world` in compose masks terrain beyond bounds — the visible
  sea fringe outside bounds is rendered water, not fill. Cutting it
  = cutting real content at south/west edges (verified ~99% land there).
- JPEG dimensions over ~65k px break browsers/tools; sectors at ~17.6k
  are the sweet spot. 8192 px mids exist in `island_work\sectors\mid\`
  (not published — repo stayed lean per user decision).
- `island_cog.tif` is ~3 GB: over GitHub's 2 GB release-asset limit → MEGA.
- winget has NO `Mega.MEGAcmd` package (it's a different "MEGA");
  MEGAsync GUI works fine for uploads via the sync folder.
- `gdal_translate` isn't on PATH — always call
  `"C:\Program Files\GDAL\gdal_translate.exe"`.

## Verification quickie

After pipeline changes: `python app/export_sector_images.py B2`,
open http://localhost:27721/sectors, click B2 — check edges for
fill-stripes (pure flat sea color inside land = missing tile) and
that the sector reaches the world edge (no cropped margin).
