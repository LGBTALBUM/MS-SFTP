'use strict';
// All panels share one DOM and one WebView bridge. Closing a panel only hides it.
(() => {
  const area = document.getElementById('workspace');
  const ids = ['connection','local','remote','transfer','logs'];
  const limits = {connection:[365,164],local:[275,190],remote:[275,190],transfer:[340,155],logs:[265,125]};
  const windows = Object.fromEntries(ids.map(id=>[id,area.querySelector(`[data-window="${id}"]`)]));
  const key = 'ms-sftp-workspace-v03';
  let layout = {}, order = [...ids], active = 'connection', interaction = null, previous = null;
  const bounds = () => ({w:area.clientWidth,h:area.clientHeight});
  const clamp = (n,min,max) => Math.min(Math.max(n,min),Math.max(min,max));
  const finite = n => typeof n==='number' && Number.isFinite(n);
  function fit(id,r,b=bounds()) {
    const [minW,minH]=limits[id];
    const w=clamp(r.w,Math.min(minW,b.w),b.w), h=clamp(r.h,Math.min(minH,b.h),b.h);
    return {...r,w,h,x:clamp(r.x,0,b.w-w),y:clamp(r.y,0,b.h-h)};
  }
  function defaults() {
    const {w,h}=bounds(), g=8, left=Math.floor((w-3*g)/2), right=w-3*g-left;
    const top=w<720?250:208;
    const mid=Math.max(190,Math.round((h-top-4*g)*.57));
    const bottom=Math.max(155,h-top-mid-4*g);
    const rect=(x,y,w,h)=>({x,y,w,h,hidden:false,max:false});
    return {connection:rect(g,g,w-2*g,top),local:rect(g,top+2*g,left,mid),remote:rect(left+2*g,top+2*g,right,mid),transfer:rect(g,top+mid+3*g,left,bottom),logs:rect(left+2*g,top+mid+3*g,right,bottom)};
  }
  function render() {
    const b=bounds();
    for(const id of ids){
      const item=layout[id], el=windows[id];
      const r=item.max?{x:0,y:0,w:b.w,h:b.h}:item;
      Object.assign(el.style,{left:`${r.x}px`,top:`${r.y}px`,width:`${r.w}px`,height:`${r.h}px`,zIndex:String(order.indexOf(id)+1)});
      el.hidden=item.hidden;el.classList.toggle('active',active===id);el.classList.toggle('maximized',item.max);
      const max=el.querySelector('[data-max]');max.title=item.max?'還原':'最大化';max.setAttribute('aria-label',max.title);max.setAttribute('aria-pressed',String(item.max));
      for(const button of document.querySelectorAll(`[data-open="${id}"]`)){button.classList.toggle('is-open',!item.hidden);button.setAttribute('aria-pressed',String(!item.hidden));}
    }
  }
  function save(){try{localStorage.setItem(key,JSON.stringify({layout,order,active,bounds:bounds()}));}catch{/* storage unavailable: layout stays in memory */}}
  function activate(id){if(layout[id].hidden)return;active=id;order=order.filter(x=>x!==id);order.push(id);render();}
  function show(id){if(!ids.includes(id))return;layout[id].hidden=false;activate(id);if(id==='logs')window.dispatchEvent(new Event('ms-sftp-log-shown'));save();}
  function hide(id){layout[id].hidden=true;if(active===id)active=[...order].reverse().find(x=>!layout[x].hidden)||null;render();save();}
  function maximize(id){layout[id].max=!layout[id].max;activate(id);save();}
  function reset(){layout=defaults();for(const id of ids)layout[id]=fit(id,layout[id]);order=[...ids];active='connection';activate(active);window.dispatchEvent(new Event('ms-sftp-log-shown'));save();}
  function restore(){
    try{
      const saved=JSON.parse(localStorage.getItem(key)||'null');if(!saved||!saved.bounds||!finite(saved.bounds.w)||!finite(saved.bounds.h)||saved.bounds.w<=0||saved.bounds.h<=0)return false;
      const b=bounds();
      for(const id of ids){const r=saved.layout?.[id];if(!r||!['x','y','w','h'].every(k=>finite(r[k])))return false;layout[id]=fit(id,{x:r.x*b.w/saved.bounds.w,y:r.y*b.h/saved.bounds.h,w:r.w*b.w/saved.bounds.w,h:r.h*b.h/saved.bounds.h,hidden:r.hidden===true,max:r.max===true},b);}
      if(Array.isArray(saved.order)&&saved.order.length===ids.length&&ids.every(x=>saved.order.includes(x)))order=saved.order;
      active=[...order].reverse().find(x=>!layout[x].hidden)||null;render();return true;
    }catch{return false;}
  }
  // Title bar and eight edges/corners support mouse, pen and touch via pointer capture.
  function begin(e,id,dir){
    if(e.button!==0||layout[id].max||interaction)return;
    e.preventDefault();activate(id);const capture=e.currentTarget;capture.setPointerCapture(e.pointerId);
    interaction={id,dir,capture,pointer:e.pointerId,startX:e.clientX,startY:e.clientY,r:{...layout[id]}};
    area.classList.add('window-interaction');
  }
  function move(e){
    if(!interaction||e.pointerId!==interaction.pointer)return;
    const {id,dir,startX,startY,r}=interaction,b=bounds(),dx=e.clientX-startX,dy=e.clientY-startY;
    let {x,y,w,h}=r;const [minW,minH]=limits[id].map((v,i)=>Math.min(v,i?b.h:b.w));
    if(dir==='move'){x+=dx;y+=dy;}
    else{
      if(dir.includes('e'))w=clamp(r.w+dx,minW,b.w-r.x);
      if(dir.includes('s'))h=clamp(r.h+dy,minH,b.h-r.y);
      if(dir.includes('w')){x=clamp(r.x+dx,0,r.x+r.w-minW);w=r.x+r.w-x;}
      if(dir.includes('n')){y=clamp(r.y+dy,0,r.y+r.h-minH);h=r.y+r.h-y;}
    }
    layout[id]=fit(id,{...r,x,y,w,h},b);render();
  }
  function end(e){if(!interaction||e.pointerId!==interaction.pointer)return;const el=interaction.capture;interaction=null;area.classList.remove('window-interaction');if(el.hasPointerCapture(e.pointerId))el.releasePointerCapture(e.pointerId);save();}
  for(const id of ids){
    const el=windows[id], title=el.querySelector('.window-titlebar');
    el.addEventListener('pointerdown',()=>{if(active!==id){activate(id);save();}});
    el.addEventListener('focusin',()=>{if(active!==id){activate(id);save();}});
    title.addEventListener('pointerdown',e=>{if(!e.target.closest('button'))begin(e,id,'move');});
    title.addEventListener('dblclick',e=>{if(!e.target.closest('button'))maximize(id);});
    for(const h of el.querySelectorAll('[data-resize]'))h.addEventListener('pointerdown',e=>begin(e,id,h.dataset.resize));
    el.addEventListener('pointermove',move);el.addEventListener('pointerup',end);el.addEventListener('pointercancel',end);el.addEventListener('lostpointercapture',end);
    el.querySelector('[data-close]').addEventListener('click',()=>hide(id));el.querySelector('[data-max]').addEventListener('click',()=>maximize(id));
  }
  for(const button of document.querySelectorAll('[data-open]'))button.addEventListener('click',()=>show(button.dataset.open));
  for(const button of document.querySelectorAll('[data-reset]'))button.addEventListener('click',reset);
  if(!restore())reset();previous=bounds();
  new ResizeObserver(()=>{
    const b=bounds();if(!b.w||!b.h||b.w===previous.w&&b.h===previous.h)return;
    for(const id of ids){const r=layout[id];layout[id]=fit(id,{...r,x:r.x*b.w/previous.w,y:r.y*b.h/previous.h,w:r.w*b.w/previous.w,h:r.h*b.h/previous.h},b);}
    previous=b;render();save();
  }).observe(area);
})();
