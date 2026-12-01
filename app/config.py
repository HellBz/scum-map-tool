# config.py — zentrale pfade. reihenfolge: env-var > config.json > auto-detect.
#
# config.json im repo-root:
#   { "scum_paks": "G:\\...\\SCUM\\Content\\Paks",
#     "scum_cli":  "bin/scumstudio.exe",
#     "enblend":   "C:/Program Files/Hugin/bin/enblend.exe" }
import os, json, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))   # repo-root
_CFG_PATH = os.path.join(ROOT, 'config.json')

def _steam_libs():
    """alle steam-bibliotheken aus libraryfolders.vdf."""
    libs = [r'C:\Program Files (x86)\Steam']
    try:
        txt = open(os.path.join(libs[0], 'steamapps', 'libraryfolders.vdf'),
                   encoding='utf-8', errors='ignore').read()
        libs += [p.replace('\\\\', '\\') for p in
                 re.findall(r'"path"\s+"([^"]+)"', txt)]
    except OSError:
        pass
    return libs

def _find_scum_paks():
    for lib in _steam_libs():
        p = os.path.join(lib, 'steamapps', 'common', 'SCUM', 'SCUM',
                         'Content', 'Paks')
        if os.path.isdir(p):
            return p
    return r'G:\SteamLibrary\steamapps\common\SCUM\SCUM\Content\Paks'

_cfg = {}
if os.path.exists(_CFG_PATH):
    _cfg = json.load(open(_CFG_PATH, encoding='utf-8'))

def _cli_default():
    rel = _cfg.get('scum_cli', 'bin/scumstudio.exe')
    return rel if os.path.isabs(rel) else os.path.join(ROOT, rel)

CLI     = os.environ.get('SCUM_CLI')  or _cli_default()
PAKS    = os.environ.get('SCUM_PAKS') or _cfg.get('scum_paks') or _find_scum_paks()
ENBLEND = os.environ.get('ENBLEND')   or _cfg.get('enblend') \
          or r'C:\Program Files\Hugin\bin\enblend.exe'
