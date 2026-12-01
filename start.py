#!/usr/bin/env python3
# start.py — universeller einstieg: server + N render-shards + browser.
#
#   python start.py            # 5 shards (default)
#   python start.py 8          # 8 shards
#   python start.py 5 --block 1500 --no-browser
#
# windows: jeder prozess kriegt eine eigene konsole (logs sichtbar).
# linux/mac: prozesse laufen im hintergrund, logs -> app/island_work/*.log
import os, sys, subprocess, time, webbrowser, argparse

HERE = os.path.dirname(os.path.abspath(__file__))
APP  = os.path.join(HERE, 'app')
WORK = os.path.join(APP, 'island_work')
PORT = 27721

ap = argparse.ArgumentParser(description='scum-map-tool launcher')
ap.add_argument('shards', nargs='?', type=int, default=5, help='parallele render-shards')
ap.add_argument('--block', type=float, default=1500.0, help='block-groesse in m')
ap.add_argument('--no-browser', action='store_true')
args = ap.parse_args()

os.makedirs(WORK, exist_ok=True)

def spawn(name, argv):
    if os.name == 'nt':
        p = subprocess.Popen(argv, cwd=APP,
                             creationflags=subprocess.CREATE_NEW_CONSOLE)
    else:
        log = open(os.path.join(WORK, f'{name}.log'), 'ab')
        p = subprocess.Popen(argv, cwd=APP, stdout=log, stderr=subprocess.STDOUT,
                             start_new_session=True)
    print(f'[start] {name:<8} pid {p.pid}')

spawn('server', [sys.executable, 'map_server.py'])
time.sleep(2)

for i in range(args.shards):
    spawn(f'shard{i}', [sys.executable, 'render_island.py',
                        '--block', str(args.block),
                        '--shard', str(i), '--shards', str(args.shards)])

time.sleep(2)
if not args.no_browser:
    webbrowser.open(f'http://localhost:{PORT}/island')

print(f'\nlaueft -> http://localhost:{PORT}/island   (status + force-load)')
print(f'       -> http://localhost:{PORT}/insel    (zoom-viewer)')
print('zum stoppen: konsolenfenster der shards/server schliessen.')
