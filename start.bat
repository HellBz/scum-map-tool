@echo off
rem ============================================================
rem  scum-map-tool  --  ein klick: server + render-shards + browser
rem  optional: start.bat <anzahl shards>   (default 5)
rem ============================================================
setlocal
set "APP=%~dp0app"
set SHARDS=5
if not "%~1"=="" set SHARDS=%~1

where python >nul 2>&1 || (echo FEHLER: python nicht im PATH & pause & exit /b 1)
if not exist "%~dp0bin\scumstudio.exe" (echo FEHLER: bin\scumstudio.exe fehlt & pause & exit /b 1)

echo [start] map_server  -^>  http://localhost:27721/island
start "scum-map server" /min cmd /k "cd /d "%APP%" && python map_server.py"
timeout /t 2 >nul

set /a LAST=%SHARDS%-1
for /l %%i in (0,1,%LAST%) do (
  echo [start] render-shard %%i von %SHARDS%
  start "scum-map shard%%i" /min cmd /k "cd /d "%APP%" && python render_island.py --block 1500 --shard %%i --shards %SHARDS%"
)

timeout /t 3 >nul
start "" http://localhost:27721/island
endlocal
