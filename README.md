# scum-map-tool

High-resolution Screenshot-Tool fuer die komplette SCUM-Inselkarte.

Rendert die gesamte 15x15 km Spielwelt als Kachel-Mosaik (17,1 cm/px,
~88.000 x 88.000 px Ergebnis) ueber eine **gepatchte ScumStudio CLI** —
mit automatischer Drift-Korrektur, welt-verankerter Komposition und
Live-Status-Seite.

## Wie es funktioniert

```
scumstudio.exe (gepatcht)     render_island.py            map_server.py
+ SCUM game paks        -->   10x10 Bloecke a 1.5km   -->   /island Status-Grid
                              je 7x7 Kacheln a 2048px       /insel Leaflet-Viewer
                              matchTemplate + LSQ           Force-Load-Queue
                              --> blocks/*.png
                              --> island.tif (BigTIFF)
```

- **Renderer**: `scumstudio.exe` (ScumStudio-Fork, MIT) mit `--shots`-Batch-Modus —
  einmal Level laden, ~50 Screenshots pro Prozess. Flags: `--sea`, `--no-atmos`,
  `--no-shadows`, konstante Kameradistanz, `--pitch -89.9`, `--yaw -90`.
- **Stitching**: Kacheln werden paarweise per `cv2.matchTemplate` vermessen
  (begrenztes Suchfenster) und per Least-Squares angeglichen — kein Drift.
  15px Alpha-Feder an Blockkanten, Ueberlappung ~15 %.
- **Weltgrenzen**: -9048 m .. +5952 m auf beiden Achsen (5x5 Sektoren a 3 km,
  aus den Landscape-Sublevel-Dumps vermessen). Echtes gerendertes Wasser
  jenseits der Grenze bleibt erhalten, Terrain-Artefakte werden maskiert.
- **Robust**: PNG-Verify, atomares Schreiben, resumable — Kacheln/Bloecke
  werden uebersprungen wenn vorhanden und valide.

## Dateien

| Datei | Zweck |
|---|---|
| `render_island.py` | Haupt-Pipeline: Bloecke rendern -> `island.tif`. `--shard i/n` parallel, `--only bx,by` gezielt, `--block 1500` |
| `map_server.py` | HTTP-Server (:27721): `/island` Live-Status (10x10-Grid + komponierte Karte, kein Reload), `/insel` Leaflet-Zoom, `/force?b=` Force-Load |
| `export_sectors.py` | Schneidet die 25 SCUM-Sektor-Karten (Z4..D0) aus den Block-PNGs |
| `make_tiles.py` | Grosse PNG -> Leaflet-Tile-Pyramide (CRS.Simple) |
| `gen_block_previews.py` | `blocks_mid/` (1/4) + `blocks_low/` (1/8) JPEGs |
| `scum_map.py` | Einzel-Gebiet rendern + enblend-Stitch (Vorgaenger, weiterhin nutzbar) |
| `calib_tool.py` | Kachel-Abstand per Hand kalibrieren (Tkinter-UI) |
| `render_grid.py` | Minimaler frueher Grid-Renderer (Referenz) |
| `data/heightmap_fine.csv` | Terrain-Hoehen fuer Kamera-Alt + Land-Maske |

## Nutzung

```bat
pip install -r requirements.txt

:: ganze Insel, 5 parallele Shards:
for /l %i in (0,1,4) do start python render_island.py --block 1500 --shard %i --shards 5

:: Status + Viewer:
python map_server.py
::   http://localhost:27721/island   <- Raster + Live-Karte + Klick = Force-Load
::   http://localhost:27721/insel    <- zoombare Karte

:: danach:
python export_sectors.py            :: 25 Sektorkarten Z4..D0
python make_tiles.py island.png tiles/
```

## Voraussetzungen

- SCUM installiert (Paks unter `...\SCUM\Content\Paks`)
- **Gepatchte ScumStudio CLI** (`--shots`-Batch, `--sea`, `--no-atmos`) —
  Pfad oben in den Skripten (`CLI = .../ScumStudio/bin/scumstudio.exe`)
- Windows; ~4 GB RAM pro paralleler Instanz
