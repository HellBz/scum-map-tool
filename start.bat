@echo off
rem scum-map-tool — einstieg fuer windows (doppelklick).
rem delegiert an start.py; optional: start.bat <anzahl shards>
cd /d "%~dp0"
python start.py %*
