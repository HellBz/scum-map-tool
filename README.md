# scum-map-tool

High-resolution Screenshot-Tool fuer die komplette SCUM-Inselkarte.

Rendert die gesamte 15x15 km Spielwelt als Kachel-Mosaik (17,1 cm/px,
~88.000 x 88.000 px Ergebnis) ueber eine **gepatchte ScumStudio CLI** —
mit automatischer Drift-Korrektur, welt-verankerter Komposition und
Live-Status-Seite.

## Schnellstart

```
start.bat        :: windows doppelklick
./start.sh       :: bash/linux
python start.py  :: universal (jedes OS)
start.py 8       :: mit 8 shards statt 5
```

Status-Seite: http://localhost:27721/island  (Raster + Live-Karte, Klick = Force-Load)
Zoom-Viewer:  http://localhost:27721/insel

## Struktur

```
scum-map-tool/
+-- start.bat / start.sh / start.py   <- Einstieg (alle drei machen dasselbe)
+-- app/                   <- die eigentlichen Tools
|   +-- render_island.py   Haupt-Pipeline: Bloecke -> island.tif (--shard i/n, --only)
|   +-- map_server.py      HTTP :27721 — /island Status, /insel Leaflet, /force Queue
|   +-- export_sectors.py  25 Sektor-Karten (Z4..D0) aus Block-PNGs schneiden
|   +-- make_tiles.py      PNG -> Leaflet-Tile-Pyramide (CRS.Simple)
|   +-- gen_block_previews.py   blocks_mid/ + blocks_low/ JPEGs
|   +-- scum_map.py        Einzel-Gebiet rendern + enblend-Stitch
|   +-- calib_tool.py      Kachel-Abstand per Hand kalibrieren (Tkinter)
|   +-- render_grid.py     Minimaler Grid-Renderer (Referenz)
|   +-- data/heightmap_fine.csv   Terrain-Hoehen (Kamera-Alt + Land-Maske)
|   +-- island_work/       <- Arbeitsordner (wird angelegt; tiles/, blocks/, logs)
+-- bin/                   <- gepatchte scumstudio.exe + DLLs (ScumStudio-Fork, MIT)
+-- requirements.txt       pillow numpy opencv-python tifffile
```

## Wie es funktioniert

- **Renderer**: `bin/scumstudio.exe` (gepatchter ScumStudio-Fork) mit
  `--shots`-Batch-Modus — einmal Level laden, ~50 Screenshots pro Prozess.
  Flags: `--sea`, `--no-atmos`, `--no-shadows`, konstante Kameradistanz,
  `--pitch -89.9`, `--yaw -90`.
- **Stitching**: Kacheln paarweise per `cv2.matchTemplate` vermessen
  (begrenztes Suchfenster) + Least-Squares — kein Drift. 15px Alpha-Feder,
  ~15 % Ueberlappung.
- **Weltgrenzen**: -9048 m .. +5952 m beide Achsen (5x5 Sektoren a 3 km,
  aus Landscape-Sublevel-Dumps vermessen). Echtes gerendertes Wasser
  jenseits der Grenze bleibt erhalten, Artefakte werden maskiert.
- **Robust**: PNG-Verify, atomares Schreiben, resumable (fertige
  Kacheln/Bloecke werden uebersprungen).

## Konfiguration

`config.json` im repo-root — Reihenfolge: **env-var > config.json > auto-detect**
(auto-detect scannt die steam libraryfolders nach den SCUM-paks):

```json
{ "scum_paks": "G:\\...\\SCUM\\Content\\Paks",
  "scum_cli":  "bin/scumstudio.exe",
  "enblend":   "C:/Program Files/Hugin/bin/enblend.exe" }
```

| env-var | ueberschreibt |
|---|---|
| `SCUM_CLI` | `scum_cli` |
| `SCUM_PAKS` | `scum_paks` |
| `ENBLEND` | `enblend` |

## Voraussetzungen

- SCUM installiert (Paks)
- `pip install -r requirements.txt`
- ~4 GB RAM pro parallelem Shard
