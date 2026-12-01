# raster-render via gepatchtem scumstudio cli
# usage: render_grid.py CX CY NX NY STEP_M FOV DIST_M SIZE OUTDIR
import subprocess, sys, os, json
sys.stdout.reconfigure(line_buffering=True)

HERE=os.path.dirname(os.path.abspath(__file__))
CLI=os.environ.get('SCUM_CLI', os.path.join(HERE, '..', 'bin', 'scumstudio.exe'))
PAKS=os.environ.get('SCUM_PAKS', r'G:\SteamLibrary\steamapps\common\SCUM\SCUM\Content\Paks')
CX,CY,NX,NY,STEP,FOV,DIST,SIZE,OUT = sys.argv[1:10]
CX,CY=float(CX),float(CY); NX,NY=int(NX),int(NY); STEP=float(STEP)
DIST_M=float(DIST)
os.makedirs(OUT,exist_ok=True)
for i in range(NX):
    for j in range(NY):
        x=CX+(i-(NX-1)/2)*STEP*100   # m -> cm
        y=CY+(j-(NY-1)/2)*STEP*100
        fn=f'{OUT}/{int(x)}_{int(y)}.png'
        if os.path.exists(fn): continue
        cmd=[CLI,'render','level',PAKS,
             '--around',f'{x},{y},0','--radius','15000',
             '--target',f'{x},{y},0','--dist',str(DIST_M*100),
             '--pitch','-89','--yaw','-90','--fov',FOV,'--size',SIZE,
             '--no-shadows','--hour','13.5','--no-grid','--samples','4','-o',fn]
        r=subprocess.run(cmd,capture_output=True,text=True)
        ok=os.path.exists(fn)
        line=[l for l in r.stdout.splitlines() if l.startswith('frame:')]
        print(fn,'OK' if ok else 'FAIL', line[0] if line else r.stderr[:120])
