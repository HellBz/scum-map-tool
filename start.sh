#!/usr/bin/env bash
# scum-map-tool — einstieg fuer bash/git-bash/linux.
#   ./start.sh            (5 shards)
#   ./start.sh 8          (8 shards)
cd "$(dirname "$0")" || exit 1
command -v python3 >/dev/null && PY=python3 || PY=python
"$PY" start.py "$@"
