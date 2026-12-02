# SCUM-Map-Server: leaflet-viewer + render-jobs fuer scum_map.py
#   python map_server.py [port]   (default 27721)
import http.server, json, os, subprocess, sys, threading, time, re
sys.stdout.reconfigure(line_buffering=True)

BASE  = os.path.dirname(os.path.abspath(__file__))
MAPS  = os.path.join(BASE, 'maps')
PORT  = int(sys.argv[1]) if len(sys.argv) > 1 else 27721
os.makedirs(MAPS, exist_ok=True)
jobs = {}

def list_maps():
    out = []
    for d in sorted(os.listdir(MAPS)):
        mj = os.path.join(MAPS, d, 'meta.json')
        if os.path.exists(mj):
            m = json.load(open(mj)); m['name'] = d; out.append(m)
    return out

PAGE = """<!doctype html><html><head>
<meta charset="utf-8"><title>SCUM Map</title>
<link rel="stylesheet" href="https://unpkg.com/leaflet@1.9.4/dist/leaflet.css">
<script src="https://unpkg.com/leaflet@1.9.4/dist/leaflet.js"></script>
<style>
html,body,#map{height:100%;margin:0;background:#111}
.hud{position:absolute;z-index:1000;top:10px;left:50px;background:#000c;color:#fff;
     padding:8px 10px;border-radius:6px;font:13px monospace;line-height:1.6}
.hud select,.hud button,.hud input{background:#222;color:#fff;border:1px solid #555;
     border-radius:4px;padding:3px 6px;font:12px monospace}
.hud button{cursor:pointer}
#job{position:absolute;z-index:1000;bottom:10px;left:50px;background:#000c;color:#8f8;
     padding:6px 10px;border-radius:6px;font:12px monospace;white-space:pre;display:none}
</style></head><body>
<div id="map"></div>
<div class="hud">
  Karte: <select id="sel"></select><br>
  Gebiet: <span id="area">Rechteck ziehen (Shift+Drag)</span><br>
  <label><input type="checkbox" id="trees"> B&auml;ume weg</label>
  <label><input type="checkbox" id="hq" checked> HQ 4x</label>
  <button id="go">Rendern</button>
  <a href="/island" style="color:#8cf">Insel-Status</a>
</div>
<div id="job"></div>
<script>
let layer=null, meta=null, sel=null;
const map=L.map('map',{crs:L.CRS.Simple,minZoom:-3,maxZoom:8,zoomSnap:0.25,attributionControl:false});
const jd=document.getElementById('job');
function loadMap(name){
  fetch('/api/meta?name='+name).then(r=>r.json()).then(m=>{
    meta=m; if(layer)map.removeLayer(layer);
    const S=Math.pow(2,m.maxzoom);          // zoom maxzoom = 1:1 pixel
    const b=[[-m.height/S,0],[0,m.width/S]];
    layer=L.imageOverlay('/api/img?name='+name,b).addTo(map);   // platzhalter falls keine tiles
    if(m.tiles){ map.removeLayer(layer);
      layer=L.tileLayer('/tiles/'+name+'/{z}/{x}/{y}.png',{maxNativeZoom:m.maxzoom,
        minNativeZoom:0,bounds:b,noWrap:true}).addTo(map);}
    map.fitBounds(b);
  });
}
fetch('/api/maps').then(r=>r.json()).then(ms=>{
  const s=document.getElementById('sel');
  ms.forEach(m=>{const o=document.createElement('option');o.value=o.textContent=m.name;s.append(o)});
  if(ms.length){s.value=ms[ms.length-1].name;loadMap(s.value)}
  s.onchange=()=>loadMap(s.value);
});
// rechteck-auswahl: shift+drag
let drag=null;
map.on('mousedown',e=>{if(!e.originalEvent.shiftKey||!meta)return;drag=e.latlng;
  if(sel)map.removeLayer(sel);map.dragging.disable()});
map.on('mousemove',e=>{
  if(drag){if(sel)map.removeLayer(sel);sel=L.rectangle([drag,e.latlng],
    {color:'#0f0',weight:1}).addTo(map);
    const a=ue(drag),b=ue(e.latlng);
    document.getElementById('area').textContent=
      `X ${Math.min(a[0],b[0]).toFixed(0)}..${Math.max(a[0],b[0]).toFixed(0)}  `+
      `Y ${Math.min(a[1],b[1]).toFixed(0)}..${Math.max(a[1],b[1]).toFixed(0)}  `+
      `(${Math.abs(a[0]-b[0])/100|0}x${Math.abs(a[1]-b[1])/100|0} m)`;
  }});
map.on('mouseup',()=>{if(drag){drag=null;map.dragging.enable()}});
function ue(latlng){ // bildpx = coord * 2^maxzoom; bild ist 180° gedreht: px-> -x, py-> -y
  const S=Math.pow(2,meta.maxzoom);
  const px=latlng.lng*S, py=-latlng.lat*S;
  return [Number(meta.ue_cx)-(px-meta.width/2)*Number(meta.m_per_px)*100,
          Number(meta.ue_cy)+(meta.height/2-py)*Number(meta.m_per_px)*100];
}
document.getElementById('go').onclick=()=>{
  if(!sel||!meta){alert('erst gebiet waehlen');return}
  const a=ue(sel.getBounds().getNorthEast()),b=ue(sel.getBounds().getSouthWest());
  const cx=(a[0]+b[0])/2, cy=(a[1]+b[1])/2;
  const w=Math.abs(a[0]-b[0])/100, h=Math.abs(a[1]-b[1])/100;
  jd.style.display='block'; jd.textContent='render startet...';
  fetch('/api/render',{method:'POST',headers:{'Content-Type':'application/json'},
    body:JSON.stringify({cx,cy,w,h,no_instances:document.getElementById('trees').checked,
      samples:document.getElementById('hq').checked?4:1,
      name:document.getElementById('sel').value+'_r'+Date.now()%10000})})
    .then(r=>r.json()).then(j=>poll(j.job));
};
function poll(id){
  fetch('/api/job?id='+id).then(r=>r.json()).then(j=>{
    const done=(j.log.match(/\[\d+,\d+\]/g)||[]).length;
    const m=j.log.match(/raster (\d+)x(\d+)/);
    const total=m?(+m[1])*(+m[2]):0;
    let phase='warte...';
    if(/fehlgeschlagen|FEHLER|EXCEPTION/.test(j.log)) phase='FEHLER';
    else if(/tile-pyramide/.test(j.log)) phase='tiles bauen';
    else if(/tiffs positioniert|enblend/.test(j.log)) phase='enblend stitch';
    else if(done>0) phase='rendern';
    const pct=total?`  ${done}/${total} kacheln`:'';
    jd.textContent=`${phase}${pct}\n`+j.log.slice(-400);
    if(j.done){jd.textContent+='\\nFERTIG: '+j.name;
      const s=document.getElementById('sel');const o=document.createElement('option');
      o.value=o.textContent=j.name;s.append(o);s.value=j.name;loadMap(j.name)}
    else setTimeout(()=>poll(id),2000)});
}
</script></body></html>"""

ISLAND_PAGE = """<!doctype html><html><head><meta charset="utf-8">
<title>Insel-Status</title>
<link href="https://fonts.googleapis.com/css2?family=Saira+Stencil+One&display=swap" rel="stylesheet">
<style>
body{background:#111;color:#eee;font:13px monospace;margin:14px}
h1,h1 a{font-family:'Saira Stencil One',Impact,sans-serif;font-weight:normal;
        letter-spacing:2px;color:#e8a04a;text-decoration:none;font-size:17px}
#row{display:flex;gap:16px;align-items:flex-start}
#grid{display:grid;gap:2px;margin:10px 0;width:min(36vh,34vw);flex-shrink:0;
      grid-template-columns:repeat(10,1fr)}
.b{aspect-ratio:1;border-radius:2px;background:#333;display:flex;
   align-items:center;justify-content:center;font-size:.7vw;cursor:pointer}
.b.done{background:#2a5}
.b.cur{background:#eb4;animation:b 1s infinite alternate}   /* auto-render (shard) */
.b.forced{background:#4af;animation:f 1s infinite alternate} /* force-klick */
@keyframes b{to{background:#a80}}
@keyframes f{to{background:#249}}
#mapin svg.gov{position:absolute;inset:0;width:100%;height:100%;z-index:50;pointer-events:none}
#mapc{position:relative;width:min(72vh,60vw);border:1px solid #444;
      background:#20566e;overflow:hidden;cursor:grab}
#mapc:active{cursor:grabbing}
#mapin{position:absolute;inset:0;transform-origin:0 0}
#mapin img{display:block;position:absolute;opacity:0;transition:opacity .5s}
#modal{display:none;position:fixed;inset:0;background:rgba(0,0,0,.88);z-index:999;
       align-items:center;justify-content:center;cursor:zoom-out}
#modal img{max-width:95vw;max-height:95vh;border:1px solid #555;box-shadow:0 0 80px #000}
#mspin{color:#e8a04a;font-family:'Saira Stencil One',Impact,sans-serif;font-size:34px;
       letter-spacing:4px;animation:spin 1.2s linear infinite}
@keyframes spin{to{transform:rotate(360deg)}}
#procs{margin-top:8px;line-height:2}
#procs a{color:#f66;text-decoration:none;margin-left:6px}
#procs a:hover{text-decoration:underline}
.ptag{display:inline-block;background:#222;border:1px solid #444;border-radius:3px;
      padding:1px 7px;margin:2px 4px 2px 0;font-size:12px}
</style></head><body>
<h1>Insel-Render Status <a href="/" style="color:#8cf">(Karte)</a>
<a href="/insel" style="color:#8f8">&gt;&gt; Insel-Karte (zoombar)</a></h1>
<div id="stat">lade...</div>
<div id="row"><div id="grid"></div><div id="mapc"><div id="mapin"></div></div></div>
<div id="procs"></div>
<div id="modal" onclick="this.style.display='none'"><div id="mspin">⟳</div><img id="mimg"></div>
<script>
let lay=null,cells={};
// raster-overlay: bild = weltgrenze (15250m), block-grid = -9048..+5952 a 1500m.
// +x welt -> links im bild, +y welt -> oben. linien per welt-koordinate positioniert.
const X0=-905160, X1=619840, Y0=-905043, Y1=619956, B=-904800, P=150000;
const fx=e=>(X1-e)/(X1-X0)*100, fy=n=>(Y1-n)/(Y1-Y0)*100;
function gov(){
  if(document.getElementById('gov')) return;
  const NS='http://www.w3.org/2000/svg', mc=document.getElementById('mapin'),
        svg=document.createElementNS(NS,'svg');
  svg.id='gov'; svg.setAttribute('class','gov');
  svg.setAttribute('viewBox','0 0 100 100'); svg.setAttribute('preserveAspectRatio','none');
  for(let i=1;i<10;i++){
    const e=B+i*P, sec=i%2==0;
    for(const [x1,y1,x2,y2] of [[fx(e),0,fx(e),100],[0,fy(e),100,fy(e)]]){
      const l=document.createElementNS(NS,'line');
      l.setAttribute('x1',x1);l.setAttribute('y1',y1);l.setAttribute('x2',x2);l.setAttribute('y2',y2);
      l.setAttribute('stroke',sec?'rgba(255,255,255,.5)':'rgba(255,255,255,.15)');
      l.setAttribute('stroke-width',sec?'2':'1'); l.setAttribute('vector-effect','non-scaling-stroke');
      svg.append(l);
    }
  }
  const ROW=['D','C','B','A','Z'], COL=['4','3','2','1','0'];
  for(let r=0;r<5;r++)for(let c=0;c<5;c++){
    const t=document.createElementNS(NS,'text');
    t.setAttribute('x',fx(B+(5-c)*2*P)+0.8); t.setAttribute('y',fy(B+(5-r)*2*P)+4.6);
    t.setAttribute('fill','rgba(232,160,74,.8)'); t.setAttribute('font-size','4.6');
    t.setAttribute('font-family',"'Saira Stencil One',Impact,sans-serif");
    t.setAttribute('stroke','rgba(0,0,0,.6)'); t.setAttribute('stroke-width','.3');
    t.setAttribute('letter-spacing','1.5');
    t.textContent=ROW[r]+COL[c]; svg.append(t);
  }
  mc.append(svg);
}
function zoom(id){
  const im=document.getElementById('mimg'),sp=document.getElementById('mspin');
  im.removeAttribute('src');                       // altes bild weg (kein stale frame)
  im.style.display='none'; sp.style.display='block';
  im.onload=()=>{sp.style.display='none';im.style.display='block'};
  im.onerror=()=>{
    im.onerror=()=>{document.getElementById('modal').style.display='none'};
    im.src='/blocks/'+id+'.png';                   // fallback roh-png
  };
  im.src='/blocks_mid/'+id+'.jpg';
  document.getElementById('modal').style.display='flex';
}
// karte zoomen: mausrad = zoom zum cursor, ziehen = pannen, doppelklick = reset
// CB = content-rect (insel-px): nur der bereich mit inhalt fuellt den frame
let mz=1,mx=0,my=0,hi=false,CB=[0,0,1,1];
const mfr=document.getElementById('mapc'), min=document.getElementById('mapin');
function upd(){
  const fw=mfr.clientWidth, fh=mfr.clientHeight, CW=CB[2]-CB[0], CH=CB[3]-CB[1],
        Lx=-CB[0]/CW*fw, Ty=-CB[1]/CH*fh;
  // content-rect deckt frame immer ab: kein rausziehen ueber den rand
  mx=Math.min(-Lx-mz*fw*CB[0]/CW, Math.max(fw-mz*fw*CB[2]/CW-Lx, mx));
  my=Math.min(-Ty-mz*fh*CB[1]/CH, Math.max(fh-mz*fh*CB[3]/CH-Ty, my));
  min.style.transform=`translate(${mx}px,${my}px) scale(${mz})`;
  const want=mz>=2;                          // reinzoomen -> mid-auflösung
  if(want!==hi){hi=want;
    min.querySelectorAll('img').forEach((im,i)=>setTimeout(()=>{
      im.src=im.src.replace(hi?'blocks_low':'blocks_mid',
                            hi?'blocks_mid':'blocks_low');
    }, i*30));                               // gestaffelt, kein batch-hit
  }
}
mfr.addEventListener('wheel',e=>{
  e.preventDefault();
  const r=mfr.getBoundingClientRect(), k=e.deltaY<0?1.3:1/1.3,
        nz=Math.min(12,Math.max(1,mz*k)),
        Lx=-CB[0]/(CB[2]-CB[0])*r.width, Ty=-CB[1]/(CB[3]-CB[1])*r.height,
        px=(e.clientX-r.left-Lx-mx)/mz, py=(e.clientY-r.top-Ty-my)/mz;
  mx-=px*(nz-mz); my-=py*(nz-mz); mz=nz; upd();
},{passive:false});
mfr.addEventListener('pointerdown',e=>{
  const sx=e.clientX-mx, sy=e.clientY-my;
  const mv=ev=>{mx=ev.clientX-sx;my=ev.clientY-sy;upd()};
  const up=()=>{removeEventListener('pointermove',mv);removeEventListener('pointerup',up)};
  addEventListener('pointermove',mv); addEventListener('pointerup',up);
});
mfr.addEventListener('dblclick',()=>{mz=1;mx=0;my=0;upd()});
document.addEventListener('keydown',e=>{
  if(e.key==='Escape') document.getElementById('modal').style.display='none'});
function paint(s){
  const done=new Set(s.done||[]),forced=new Set(s.forced||[]),
        curs=new Set((s.current||[]).map(c=>
          String(c[0]).padStart(2,'0')+'_'+String(c[1]).padStart(2,'0'))),
        cur=[...curs].join(' ');
  document.getElementById('stat').textContent=
    `${done.size}/${s.total} bloecke  |  zuletzt: ${s.updated||'-'}`+
    (cur?`  |  render gerade: ${cur}`:'')+
    '  |  gelb=auto  blau=force  |  klick=zelle  strg+klick=roh-png';
  // raster links: einmal bauen, dann nur klassen/icons
  const g=document.getElementById('grid');
  if(!Object.keys(cells).length){
    const LET=['Z','A','B','C','D'];
    for(let by=s.nby-1;by>=0;by--)for(let bx=s.nbx-1;bx>=0;bx--){
      const id=`${String(bx).padStart(2,'0')}_${String(by).padStart(2,'0')}`;
      const sec=LET[by>>1]+(bx>>1);   // 2x2 bloecke = 1 scum-sektor
      const d=document.createElement('div');
      d.title=`sektor ${sec}  |  block ${id}`;
      d.onclick=(ev)=>{
        if(d.dataset.done){
          // strg+klick: rohes block-png direkt oeffnen
          if(ev.ctrlKey) window.open('/blocks/'+id+'.png','_blank');
          else zoom(id);
        }
        else { d.className='b forced'; d.textContent='⚡';
               fetch('/force?b='+id); }
      };
      g.append(d); cells[id]=d;
    }
  }
  for(const [id,d] of Object.entries(cells)){
    const isDone=done.has(id);
    d.dataset.done=isDone?'1':'';
    d.className='b'+(isDone?' done':'')+
      (forced.has(id)?' forced':(curs.has(id)?' cur':''));
    d.textContent=isDone?'':(forced.has(id)?'⚡':(curs.has(id)?'⟳':'✕'));
  }
  // karte rechts: nur fertige bloecke als bild
  // content-rect bestimmt den sichtbaren ausschnitt (fuell-rand abgeschnitten)
  const mc=document.getElementById('mapin');
  CB=(lay.content&&lay.content[2]>lay.content[0])?lay.content:[0,0,lay.w,lay.h];
  const CW=CB[2]-CB[0], CH=CB[3]-CB[1];
  mfr.style.aspectRatio=CW+'/'+CH;
  min.style.left=(-CB[0]/CW*100)+'%';
  min.style.top=(-CB[1]/CH*100)+'%';
  min.style.width=(lay.w/CW*100)+'%';
  min.style.height=(lay.h/CH*100)+'%';
  min.style.right='auto'; min.style.bottom='auto';
  gov();
  // bloecke exakt auf ihre 1500m-zelle geclippt -> keine schlitze/ueberlappung
  const mpp=lay.m_per_px||0.17, pitch=150000.0/mpp;
  for(const [name,[ax,ay,bw,bh]] of Object.entries(lay.blocks||{})){
    if(!done.has(name) || document.getElementById('bm_'+name)) continue;
    const bx=+name.slice(0,2), by=+name.slice(3,5),
          cl=(X1/100-(B/100+(bx+1)*1500))/mpp,   // zell-anker in insel-px
          ct=(Y1/100-(B/100+(by+1)*1500))/mpp;
    // rand-bloecke: ueberlapp richtung bildrand mit anzeigen (echtes wasser)
    let dl=cl, dt=ct, dr=cl+pitch, db=ct+pitch;
    if(bx===9) dl=Math.min(dl,ax);          // bild-links (ost)
    if(bx===0) dr=Math.max(dr,ax+bw);       // bild-rechts (west)
    if(by===9) dt=Math.min(dt,ay);          // bild-oben (nord)
    if(by===0) db=Math.max(db,ay+bh);       // bild-unten (sued)
    const d=document.createElement('div');
    d.id='bm_'+name;
    d.style.cssText=`position:absolute;overflow:hidden;`+
      `left:${dl/lay.w*100}%;top:${dt/lay.h*100}%;`+
      `width:${(dr-dl)/lay.w*100}%;height:${(db-dt)/lay.h*100}%`;
    const im=document.createElement('img');
    im.loading='lazy';
    im.onload=()=>{im.style.opacity=1};
    im.src='/'+(hi?'blocks_mid':'blocks_low')+'/'+name+'.jpg';
    im.style.cssText=`position:absolute;`+
      `left:${(ax-dl)/(dr-dl)*100}%;top:${(ay-dt)/(db-dt)*100}%;`+
      `width:${bw/(dr-dl)*100}%`;
    d.onclick=()=>zoom(name);
    d.dataset.ver=(s.ver&&s.ver[name])||'';
    d.append(im); mc.append(d);
  }
  // neu gerenderte bloecke: bild erneuern ohne reload (version=mtime)
  if(s.ver) for(const name of done){
    const d=document.getElementById('bm_'+name);
    if(d && d.dataset.ver && +d.dataset.ver!==s.ver[name]){
      d.dataset.ver=s.ver[name];
      const im=d.querySelector('img');
      im.style.opacity=0;
      im.src='/'+(hi?'blocks_mid':'blocks_low')+'/'+name+'.jpg?v='+s.ver[name];
    }
  }
}
// laufende render-prozesse anzeigen + per klick killen/starten
const JOBS=[['shard0','shard 0'],['shard1','shard 1'],['shard2','shard 2'],
            ['assemble','island.tif'],['psb','island.psb']];
function jobrun(w,ps){
  return ps.some(p=>w.startsWith('shard')?p.desc==='shard '+w[5]
    :w==='assemble'?p.cmd.includes('island.tif')
    :p.desc==='psb-build');
}
function ppoll(){
  fetch('/procs').then(r=>r.json()).then(ps=>{
    const el=document.getElementById('procs');
    let h=ps.length?'<b>prozesse:</b> '+ps.map(p=>
      `<span class="ptag">${p.desc} <b>${p.pid}</b> ${p.mem}MB`+
      (p.self?'':'<a href="#" onclick="return kp('+p.pid+')">✕ kill</a>')+
      `</span>`).join(''):'';
    h+='<br><b>start:</b> '+JOBS.map(([w,l])=>
      `<span class="ptag">${l}`+
      (jobrun(w,ps)?' läuft':`<a href="#" onclick="return st('${w}')">▶ start</a>`)+
      `</span>`).join('');
    el.innerHTML=h;
  }).catch(()=>{});
}
function kp(pid){
  if(confirm('prozess '+pid+' inkl. kindprozesse killen?'))
    fetch('/kill?pid='+pid).then(ppoll);
  return false;
}
function st(w){
  fetch('/start?what='+w).then(r=>r.json())
    .then(j=>{if(!j.ok) alert(j.err); ppoll()});
  return false;
}
function poll(){
  ppoll();
  Promise.all([
    fetch('/island_status').then(r=>r.json()),
    fetch('/api/ilayout').then(r=>r.json())
  ]).then(([s,l])=>{lay=l; if(s.total) paint(s);
    else document.getElementById('stat').textContent='kein lauf';})
   .catch(()=>{});
}
poll(); setInterval(poll, 5000);
</script></body></html>"""

INSEL_PAGE = """<!doctype html><html><head><meta charset="utf-8">
<title>SCUM Insel</title>
<link rel="stylesheet" href="https://unpkg.com/leaflet@1.9.4/dist/leaflet.css">
<script src="https://unpkg.com/leaflet@1.9.4/dist/leaflet.js"></script>
<style>
html,body,#map{height:100%;margin:0;background:#0a0f14}
.hud{position:absolute;z-index:1000;top:10px;left:50px;background:#000c;color:#fff;
     padding:8px 10px;border-radius:6px;font:13px monospace;line-height:1.6}
.hud a{color:#8cf}
</style></head><body>
<div id="map"></div>
<div class="hud">Insel-Render (live aus blocks/)<br>
<a href="/island">Status</a> | <a href="/">Karte</a></div>
<script>
fetch('/api/ilayout').then(r=>r.json()).then(l=>{
  const ZMAX=9, sc=1/Math.pow(2,ZMAX);
  const crs=L.Util.extend({},L.CRS.Simple,
    {transformation:new L.Transformation(sc,0,-sc,0)});
  const map=L.map('map',{crs:crs,minZoom:0,maxZoom:ZMAX,zoomSnap:0.5,
    attributionControl:false});
  const b=[[-l.h*sc,0],[0,l.w*sc]];
  L.tileLayer('/itile/{z}/{x}/{y}.jpg',{bounds:b,noWrap:true,
    tileSize:256,maxNativeZoom:ZMAX}).addTo(map);
  map.fitBounds(b);
  map.setMaxBounds(b);                       // nicht ueber den kartenrand schieben
  map.options.maxBoundsViscosity=1.0;
  map.setMinZoom(map.getBoundsZoom(b,true)); // nicht weiter raus als karten-groesse
});
</script></body></html>"""

# --- island-tile dienst -------------------------------------------------------
SECTORS_PAGE = """<!doctype html><html><head><meta charset="utf-8">
<title>SCUM Sektoren</title><style>
html,body{margin:0;background:#101418;color:#cfd8e3;font:13px monospace}
#grid{display:grid;grid-template-columns:repeat(5,1fr);gap:4px;padding:8px}
.c{position:relative;aspect-ratio:1;background:#1a222c;border:1px solid #2a3542;
   cursor:pointer;overflow:hidden}
.c img{width:100%;height:100%;object-fit:cover;display:block}
.c .lb{position:absolute;left:5px;top:3px;color:#e8a04a;font:700 16px monospace;
   text-shadow:0 0 4px #000}
.c .dim{position:absolute;right:5px;bottom:3px;color:#9fb0c0;font-size:10px;
   text-shadow:0 0 3px #000}
.c.miss img{display:none}.c.miss::after{content:'exportiert noch…';
   position:absolute;inset:0;display:flex;align-items:center;justify-content:center;
   color:#5a6a7a;font-size:11px}
#mv{position:fixed;inset:0;background:#000d;display:none;flex-direction:column}
#mvt{display:flex;gap:8px;align-items:center;padding:6px;background:#000a}
#mvt button{background:#222;color:#fff;border:1px solid #555;border-radius:4px;
   padding:4px 10px;cursor:pointer;font:12px monospace}
#mvb{flex:1;overflow:auto}#mvb img{display:block}
</style></head><body>
<div id="grid"></div>
<div id="mv"><div id="mvt"><b id="mvn"></b>
<button onclick="zs(.25)">25%</button><button onclick="zs(.5)">50%</button>
<button onclick="zs(1)">100%</button>
<span id="mzi"></span>
<button style="margin-left:auto"
  onclick="document.getElementById('mv').style.display='none'">✕ esc</button>
</div><div id="mvb"><img id="mi"></div></div>
<script>
let meta={},cur=null;
const g=document.getElementById('grid');
for(let r=0;r<5;r++)for(let c=0;c<5;c++){       // D..Z oben->unten, 0..4 links->rechts
  const sec='DCBAZ'[r]+'01234'[c], d=document.createElement('div');
  d.className='c';
  d.innerHTML=`<span class="lb">${sec}</span><span class="dim" id="d_${sec}"></span>`;
  const im=new Image(); im.loading='lazy';
  im.onerror=()=>d.classList.add('miss');
  im.src='/sec_prev/'+sec+'.jpg?v='+(Math.random()*1e9|0);
  d.append(im); d.onclick=()=>open_sec(sec); g.append(d);
}
fetch('/sectors_status').then(r=>r.json()).then(m=>{meta=m;
  for(const[s,v]of Object.entries(m))
    if(document.getElementById('d_'+s))
      document.getElementById('d_'+s).textContent=v[2]+'×'+v[3];});
function open_sec(s){cur=s;document.getElementById('mvn').textContent='sektor '+s;
  const im=document.getElementById('mi'); im.removeAttribute('src');
  im.src='/sec_img/'+s+'.jpg?w=8192'; zs(.5);
  document.getElementById('mv').style.display='flex'}
function zs(f){if(!cur)return;const im=document.getElementById('mi'),m=meta[cur];
  im.style.width=Math.round(8192*f)+'px';
  document.getElementById('mzi').textContent=m?
    'anzeige ~'+Math.round(m[2]*f/2)+'px | echt '+m[2]+'×'+m[3]:''}
document.addEventListener('keydown',e=>{
  if(e.key==='Escape')document.getElementById('mv').style.display='none'});
</script></body></html>"""

import io, math
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
ILOCK = threading.Lock()
ICACHE = {}          # name -> PIL image (full res), kleine LRU
ICACHE_MAX = 3

# force-load: angeklickte bloecke einzeln nachrendern (queue -> worker-thread)
import queue as _queue
force_q = _queue.Queue()
forced_set = set()
def _force_worker():
    while True:
        b = force_q.get()
        try:
            subprocess.run([sys.executable,
                            os.path.join(BASE, 'render_island.py'),
                            '--block', '1500', '--only', b.replace('_', ','),
                            '--shard', '90'])
        except Exception:
            pass
        forced_set.discard(b)
        force_q.task_done()
for _ in range(2):
    threading.Thread(target=_force_worker, daemon=True).start()

def ilayout():
    f = os.path.join(BASE, 'island_work', 'layout.json')
    lay = json.load(open(f)) if os.path.exists(f) else {'w': 1, 'h': 1, 'blocks': {}}
    # pending-bloecke: anker+geschaetzte groesse wie render_island.block_anchor
    SIZE=2048; FOV=4.0; ALT=5000.0; OV=0.15; BLOCK_M=1500.0
    fp = 2*ALT*math.tan(math.radians(FOV/2)); mpp = fp/SIZE
    step = fp*(1-OV); tpb = math.ceil(BLOCK_M/step)+1
    # nominale zelle (1500m-pitch, ohne render-ueberhang) -> raster bleibt sauber
    pitch_px = int(BLOCK_M*100.0 / mpp)
    IX1, IY1 = 619840.0, 619956.0; BX0, BY0 = -904800.0, -904800.0
    for by in range(10):
        for bx in range(10):
            k = f'{bx:02d}_{by:02d}'
            if k in lay['blocks']: continue
            east  = BX0/100 + (bx+1)*BLOCK_M     # oestliche zellkante = bild-links
            north = BY0/100 + (by+1)*BLOCK_M     # noerdliche zellkante = bild-oben
            lay['blocks'][k] = [int((IX1/100-east)/mpp),
                                int((IY1/100-north)/mpp), pitch_px, pitch_px]
            lay.setdefault('pending', []).append(k)
    return lay

def _tier(name, z):
    """bildquelle je zoom: z<=4 -> 1/8 jpg, z<=7 -> 1/4 jpg, sonst volles png.
    faellt auf die naechst-beste vorhandene stufe zurueck (nie ueberspringen)."""
    wdir = os.path.join(BASE, 'island_work')
    want = 8 if z <= 4 else (4 if z <= 7 else 1)
    order = [(8, 'blocks_low', '.jpg'), (4, 'blocks_mid', '.jpg'),
             (1, 'blocks', '.png')]
    order.sort(key=lambda t: abs(t[0] - want))
    for factor, sub, ext in order:
        f = os.path.join(wdir, sub, name + ext)
        if os.path.exists(f): return f, factor
    return None, 1

def island_tile(z, x, y):
    """256px-tile aus den block-bildern zusammensetzen (region in insel-px)."""
    lay = ilayout()
    span = 256 << (9 - z)                    # insel-px pro tile-kante
    rx0, ry0, rx1, ry1 = x*span, y*span, x*span+span, y*span+span
    out = Image.new('RGB', (256, 256), (10, 15, 20))
    sc = 256.0 / span                        # insel-px -> tile-px
    for name, (ax, ay, aw, ah) in lay['blocks'].items():
        ix0, iy0 = max(ax, rx0), max(ay, ry0)
        ix1, iy1 = min(ax+aw, rx1), min(ay+ah, ry1)
        if ix1 <= ix0 or iy1 <= iy0: continue
        f, fac = _tier(name, z)
        if not f: continue
        key = (name, fac)
        with ILOCK:
            img = ICACHE.get(key)
            if img is None:
                img = Image.open(f); img.load()
                if len(ICACHE) >= ICACHE_MAX: ICACHE.pop(next(iter(ICACHE)))
                ICACHE[key] = img
            elif next(iter(ICACHE)) != key:
                ICACHE[key] = ICACHE.pop(key)   # zuletzt benutzt -> hinten
        px0, py0 = int((ix0-ax)/fac), int((iy0-ay)/fac)
        px1, py1 = int(math.ceil((ix1-ax)/fac)), int(math.ceil((iy1-ay)/fac))
        pw = max(1, round((ix1-ix0)*sc)); ph = max(1, round((iy1-iy0)*sc))
        piece = img.crop((px0, py0, min(px1, img.width), min(py1, img.height)))
        if piece.size != (pw, ph): piece = piece.resize((pw, ph))
        out.paste(piece.convert('RGB'),
                  (round((ix0-rx0)*sc), round((iy0-ry0)*sc)))
    buf = io.BytesIO(); out.save(buf, 'JPEG', quality=85)
    return buf.getvalue()

def list_procs():
    """laufende render-prozesse (shards, force-worker, restart-loops, scumstudio)
    via powershell-CIM abfragen. liefert [{pid,desc,mem,self}]."""
    try:
        out = subprocess.check_output(
            ['powershell', '-NoProfile', '-Command',
             "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match "
             "'render_island|scumstudio|map_server|build_psb|magick' } | Select-Object ProcessId, Name, "
             "WorkingSetSize, CommandLine | ConvertTo-Json -Compress"],
            text=True, timeout=15, stderr=subprocess.DEVNULL)
        ps = json.loads(out) if out.strip() else []
        if isinstance(ps, dict): ps = [ps]
    except Exception:
        return []
    me = os.getpid()
    res = []
    for p in ps:
        cmdl = p.get('CommandLine') or ''
        if 'Get-CimInstance' in cmdl or '-Command' in cmdl and 'Win32_Process' in cmdl:
            continue                                  # die abfrage selbst
        pid = int(p['ProcessId']); name = p.get('Name') or ''
        m = re.search(r'--only\s+(\d+),(\d+)', cmdl)
        if 'scumstudio' in name.lower():   desc = 'scumstudio render'
        elif 'map_server' in cmdl:         desc = 'server'
        elif 'island.tif' in cmdl:         desc = 'tif-assemble'  # vor --only pruefen
        elif m:                            desc = f'force {m.group(1)}_{m.group(2)}'
        elif 'for i in' in cmdl:           desc = 'restart-loop'
        elif (m := re.search(r'--shard\s+(\d+)', cmdl)):
            desc = 'shard ' + m.group(1)
        elif 'build_psb' in cmdl:          desc = 'psb-build'
        elif 'magick' in name.lower():     desc = 'magick (psb)'
        else:                              desc = 'render_island'
        res.append({'pid': pid, 'desc': desc, 'name': name, 'self': pid == me,
                    'cmd': cmdl[:400],
                    'mem': int((p.get('WorkingSetSize') or 0) / 1048576)})
    return res

def start_job(what):
    """render-jobs von der seite starten - whitelist, kein freies kommando.
    dedupe: nichts doppelt (laufende prozesse via list_procs geprueft)."""
    wdir = os.path.join(BASE, 'island_work')
    py, procs = sys.executable, list_procs()
    if what.startswith('shard') and what[5:] in ('0', '1', '2'):
        i = what[5:]
        if any(re.search(rf'--shard\s+{i}(?!\d)', p['cmd']) for p in procs):
            return {'ok': False, 'err': f'shard {i} läuft schon'}
        cmd = [py, os.path.join(BASE, 'render_island.py'), '--block', '1500',
               '--workdir', wdir, '--shards', '3', '--shard', i]
        log = os.path.join(wdir, f'render_s{i}.log')
    elif what == 'assemble':
        if any('island.tif' in p['cmd'] for p in procs):
            return {'ok': False, 'err': 'tif-assemble läuft schon'}
        cmd = [py, os.path.join(BASE, 'render_island.py'), '--block', '1500',
               '--only', '99,99', '--shard', '0', '--shards', '1',
               '--workdir', wdir, '--out', os.path.join(wdir, 'island.tif')]
        log = os.path.join(wdir, 'assemble.log')
    elif what == 'psb':
        if any('build_psb' in p['cmd'] or 'island.psb' in p['cmd'] for p in procs):
            return {'ok': False, 'err': 'psb-build läuft schon'}
        cmd = [py, os.path.join(BASE, 'build_psb.py')]
        log = os.path.join(wdir, 'psb.log')
    else:
        return {'ok': False, 'err': 'unbekannter job'}
    det = getattr(subprocess, 'CREATE_NEW_PROCESS_GROUP', 0) | \
          getattr(subprocess, 'DETACHED_PROCESS', 0)
    subprocess.Popen(cmd, stdout=open(log, 'ab'), stderr=subprocess.STDOUT,
                     cwd=BASE, creationflags=det)
    return {'ok': True}

def kill_proc(pid_s):
    """prozess killen (inkl. kindprozesse) - nur render-bezogene, nie der server."""
    try: pid = int(pid_s)
    except (TypeError, ValueError): return {'ok': False, 'err': 'bad pid'}
    if pid == os.getpid():
        return {'ok': False, 'err': 'eigener server'}
    if not any(p['pid'] == pid for p in list_procs()):
        return {'ok': False, 'err': 'kein render-prozess'}
    r = subprocess.run(['taskkill', '/F', '/T', '/PID', str(pid)],
                       capture_output=True, text=True, timeout=15)
    return {'ok': r.returncode == 0, 'err': (r.stdout + r.stderr).strip()[-200:]}

def run_job(jid, p):
    name = f"r{int(time.time())%10**8}"
    out_png = os.path.join(BASE, f'{name}.png')
    cmd = [sys.executable, os.path.join(BASE, 'scum_map.py'),
           '--cx', str(p['cx']), '--cy', str(p['cy']),
           '--w', str(max(10, p['w'])), '--h', str(max(10, p['h'])),
           '--out', out_png, '--samples', str(p.get('samples', 4))]
    if p.get('no_instances'): cmd.append('--no-instances')
    j = jobs[jid]; j['log'] = ''
    try:
        r = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                             text=True, cwd=BASE)
        for line in r.stdout:
            j['log'] += line
        r.wait()
        if r.returncode == 0 and os.path.exists(out_png):
            j['log'] += f'\ntile-pyramide...\n'
            meta_args = [sys.executable, os.path.join(BASE, 'make_tiles.py'),
                         out_png, os.path.join(MAPS, name),
                         f'ue_cx={p["cx"]}', f'ue_cy={p["cy"]}']
            # m_per_px kommt aus dem render-log
            mm = re.search(r'([\d.]+) cm/px', j['log'])
            if mm: meta_args.append(f'm_per_px={float(mm.group(1))/100}')
            t = subprocess.run(meta_args, capture_output=True, text=True)
            j['log'] += t.stdout[-500:]
            # tiles-flag in meta.json
            mj = os.path.join(MAPS, name, 'meta.json')
            if os.path.exists(mj):
                m = json.load(open(mj)); m['tiles'] = True
                json.dump(m, open(mj, 'w'), indent=1)
            j['name'] = name
        else:
            j['log'] += f'\nFEHLER rc={r.returncode}'
    except Exception as e:
        j['log'] += f'\nEXCEPTION {e}'
    j['done'] = True

class H(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def _send(self, data, ct='text/html', code=200):
        b = data if isinstance(data, bytes) else data.encode()
        self.send_response(code); self.send_header('Content-Type', ct)
        self.send_header('Content-Length', str(len(b))); self.end_headers()
        self.wfile.write(b)
    def do_GET(self):
        path = self.path.split('?')[0]
        from urllib.parse import urlparse, parse_qs
        q = parse_qs(urlparse(self.path).query)
        if path == '/': self._send(PAGE)
        elif path == '/island': self._send(ISLAND_PAGE)
        elif path == '/insel': self._send(INSEL_PAGE)
        elif path == '/sectors': self._send(SECTORS_PAGE)
        elif path == '/sectors_status':
            sj = os.path.join(BASE, 'island_work', 'sectors', 'sectors.json')
            self._send(open(sj,'rb').read() if os.path.exists(sj) else b'{}',
                       'application/json')
        elif path.startswith('/sec_img/'):
            # sektor-vollbild, optional serverseitig verkleinert (?w=)
            f = os.path.join(BASE, 'island_work', 'sectors',
                             os.path.basename(path[8:]))
            w = int(q.get('w', ['0'])[0] or 0)
            if not os.path.isfile(f): self._send(b'', code=404)
            elif w > 0:
                im = Image.open(f); im.load()
                if w < im.width:
                    im = im.resize((w, int(im.height * w / im.width)))
                b = io.BytesIO(); im.convert('RGB').save(b, 'JPEG', quality=88)
                self._send(b.getvalue(), 'image/jpeg')
            else: self._send(open(f,'rb').read(), 'image/jpeg')
        elif path.startswith('/sec_prev/'):
            f = os.path.join(BASE, 'island_work', 'sectors', 'prev',
                             os.path.basename(path[10:]))
            if os.path.isfile(f): self._send(open(f,'rb').read(), 'image/jpeg')
            else: self._send(b'', code=404)
        elif path == '/api/ilayout':
            self._send(json.dumps(ilayout()), 'application/json')
        elif path.startswith('/itile/'):
            try:
                z, x, y = (int(v) for v in path[7:].replace('.jpg','').split('/'))
                self._send(island_tile(z, x, y), 'image/jpeg')
            except Exception as e:
                self._send(str(e).encode(), code=500)
        elif path == '/island_status':
            sf = os.path.join(BASE, 'island_work', 'status.json')
            d = json.loads(open(sf).read()) if os.path.exists(sf) else {}
            d['forced'] = list(forced_set)
            # aktuelle bloecke aller shards (cur_N.json prozessweise)
            cur = []
            wdir = os.path.join(BASE, 'island_work')
            for cf in os.listdir(wdir) if os.path.isdir(wdir) else []:
                if cf.startswith('cur_') and cf.endswith('.json'):
                    try: cur.append(json.load(open(os.path.join(wdir, cf)))['current'])
                    except Exception: pass
            d['current'] = cur
            # version = mtime pro block-png -> client laedt geaenderte bilder neu
            bdir = os.path.join(BASE, 'island_work', 'blocks')
            d['ver'] = {f[:-4]: int(os.path.getmtime(os.path.join(bdir, f)))
                        for f in os.listdir(bdir) if f.endswith('.png')} \
                       if os.path.isdir(bdir) else {}
            self._send(json.dumps(d), 'application/json')
        elif path == '/force':
            b = q.get('b', [''])[0]
            import re
            if re.match(r'^\d{1,2}_\d{1,2}$', b) and b not in forced_set:
                forced_set.add(b); force_q.put(b)
            self._send('{}', 'application/json')
        elif path == '/procs':
            self._send(json.dumps(list_procs()), 'application/json')
        elif path == '/kill':
            self._send(json.dumps(kill_proc(q.get('pid', [''])[0])),
                       'application/json')
        elif path == '/start':
            self._send(json.dumps(start_job(q.get('what', [''])[0])),
                       'application/json')
        elif path == '/island_preview':
            pf = os.path.join(BASE, 'island_work', 'island_preview.png')
            if os.path.exists(pf): self._send(open(pf,'rb').read(), 'image/png')
            else: self._send(b'', code=404)
        elif path.startswith('/blocks/'):
            f = os.path.join(BASE, 'island_work', 'blocks', path[8:])
            if os.path.isfile(f): self._send(open(f,'rb').read(), 'image/png')
            else: self._send(b'', code=404)
        elif path.startswith('/blocks_low/') or path.startswith('/blocks_mid/'):
            f = os.path.join(BASE, 'island_work', path[1:])
            if os.path.isfile(f): self._send(open(f,'rb').read(), 'image/jpeg')
            else: self._send(b'', code=404)
        elif path == '/api/maps': self._send(json.dumps(list_maps()), 'application/json')
        elif path == '/api/meta':
            n = q['name'][0]; mj = os.path.join(MAPS, n, 'meta.json')
            if os.path.exists(mj):
                m = json.load(open(mj))
                m['tiles'] = os.path.isdir(os.path.join(MAPS, n, '0'))
                self._send(json.dumps(m), 'application/json')
            else: self._send('{}', 'application/json')
        elif path == '/api/img':
            n = q['name'][0]; src = os.path.join(BASE, n + '.png')
            if os.path.exists(src): self._send(open(src,'rb').read(), 'image/png')
            else: self._send(b'', code=404)
        elif path == '/api/job':
            j = jobs.get(q['id'][0], {})
            self._send(json.dumps({'log': j.get('log',''), 'done': j.get('done', False),
                                   'name': j.get('name','')}), 'application/json')
        elif path.startswith('/tiles/'):
            f = os.path.join(MAPS, path[7:])
            if os.path.isfile(f): self._send(open(f,'rb').read(), 'image/png')
            else: self._send(b'', code=404)
        else: self._send(b'404', code=404)
    def do_POST(self):
        if self.path == '/api/render':
            p = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            jid = f'j{int(time.time()*1000)%10**9}'
            jobs[jid] = {'done': False}
            threading.Thread(target=run_job, args=(jid, p), daemon=True).start()
            self._send(json.dumps({'job': jid}), 'application/json')
        else: self._send(b'404', code=404)

print(f'map-server auf http://localhost:{PORT}')
http.server.ThreadingHTTPServer(('', PORT), H).serve_forever()
