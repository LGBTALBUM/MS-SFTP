'use strict';
const $=id=>document.getElementById(id), bridge=window.chrome?.webview;
const panes={local:{entries:[],selected:new Set(),anchor:null,sort:'name',descending:false},remote:{entries:[],selected:new Set(),anchor:null,sort:'name',descending:false}};
const nativeWindow=new URLSearchParams(location.search).get('window')||'connection';
document.body.dataset.native=nativeWindow;
for(const el of document.querySelectorAll('[data-window]'))el.hidden=el.dataset.window!==nativeWindow;
let state={busy:false,connected:false,cancellable:false,protocol:'sftp'}, drag=null, dragToken='';
let locale='zh-TW', strings={}, lastStats=null, hasJob=false, lastNotice='', savedPassword=false, savedProxyPassword=false;
const staticText=[], staticAttrs=[];
const walker=document.createTreeWalker(document.getElementById('root'),NodeFilter.SHOW_TEXT);
while(walker.nextNode()){const n=walker.currentNode; const key=n.nodeValue.trim();if(key && !n.parentElement.closest('select option, #connection, #job, #notice'))staticText.push([n,n.nodeValue,key]);}
for(const el of document.querySelectorAll('[aria-label],[title]'))for(const attr of ['aria-label','title'])if(el.hasAttribute(attr))staticAttrs.push([el,attr,el.getAttribute(attr)]);
function t(key,...args){return (strings[key]??key).replace(/\{(\d+)\}/g,(m,i)=>i<args.length?String(args[i]):m);}
function statusText(value){const prefix='Incomplete; temporary file may remain: ';if(value.startsWith(prefix))return t(prefix)+value.slice(prefix.length);if(value.startsWith('Chunk '))return t('Chunk {0}',value.slice(6));if(value.startsWith('Retry '))return t('Retry {0}',value.slice(6));if(value.endsWith(' stream'))return t('{0} stream',value.slice(0,-7));return t(value);}
function applyLanguage(data){locale=data.locale;strings=data.strings;document.documentElement.lang=locale;$('locale').value=locale;collator=new Intl.Collator(locale,{numeric:true,sensitivity:'base'});
  for(const [node,original,key] of staticText){if(Object.hasOwn(strings,key))node.nodeValue=original.replace(key,t(key));}
  for(const [el,attr,key] of staticAttrs)el.setAttribute(attr,t(key));
  for(const side of ['local','remote']){const hint=$(side+'Pane').querySelector('.drop-hint');hint.textContent=t(side==='local'?'拖入遠端檔案以下載 · 保留來源':'拖入本機列表或檔案總管以上傳 · Shift 確認移動');delete hint.dataset.defaultText;$(side+'Count').textContent=t('{0} 項',panes[side].entries.length);if(panes[side].entries.length){const p=panes[side],anchor=p.anchor===null?null:p.entries[p.anchor]?.path;p.entries=sortedEntries(p.entries,p.sort,p.descending);p.anchor=anchor===null?null:p.entries.findIndex(e=>e.path===anchor);if(p.anchor===-1)p.anchor=null;drawRows(side);}}
  if(!hasJob)$('job').textContent=t('尚無傳輸任務');if(lastStats)renderStats(lastStats);if(lastNotice==='invalidOptions')$('notice').textContent=t('請檢查 Port、連線數與 Chunk 大小。');passwordHint();protocolUI();update();renderCache();
}
$('locale').onchange=()=>send('language',{locale:$('locale').value});
const protocolPorts={sftp:22,smb:445,ftp:21,ftps:21,https:443,http:80};
function proxyUI(){const smb=$('protocol').value==='smb',kind=$('proxyKind').value;if(smb&&kind!=='direct'){$('proxyKind').value='direct';clearProxySecrets();}const active=!smb&&$('proxyKind').value!=='direct';$('proxyFields').hidden=!active;$('proxyKind').options[0].textContent=t('直接連線');$('proxyHint').textContent=smb?t('SMB 由 Windows 網路堆疊管理。'):active?t('所有檔案連線均使用所選 Proxy；失敗不會改為直連。'):t('不使用 Proxy');$('proxyPassword').placeholder=savedProxyPassword?t('已儲存的密碼'):'';$('proxyKind').disabled=smb||state.busy||state.connected;for(const id of ['proxyHost','proxyPort','proxyUser','proxyPassword'])$(id).disabled=!active||state.busy||state.connected;}
function clearProxySecrets(){savedProxyPassword=false;$('proxyPassword').value='';$('proxyPassword').placeholder='';}
$('proxyKind').onchange=()=>{if(savedPassword)clearSavedPassword();clearProxySecrets();$('proxyPort').value=$('proxyKind').value==='http'?8080:1080;proxyUI();};
for(const id of ['proxyHost','proxyPort','proxyUser'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{if(savedPassword)clearSavedPassword();clearProxySecrets();});
$('proxyPassword').addEventListener('input',()=>{savedProxyPassword=false;proxyUI();});
function keyUI(){const enabled=$('protocol').value==='sftp'&&$('keyAuth').checked;$('keyFields').hidden=$('protocol').value!=='sftp';$('keyPathLabel').hidden=$('chooseKey').hidden=!enabled;$('keyAuth').disabled=state.busy||state.connected;for(const id of ['keyPath','chooseKey'])$(id).disabled=!enabled||state.busy||state.connected;$('passwordLabel').textContent=enabled?t('私鑰通行片語（選填）'):'Password';}
function protocolUI(){const p=$('protocol').value;$('secondaryGroup').hidden=p!=='sftp';$('proxyGroup').hidden=p==='smb';$('secondaryFields').hidden=p!=='sftp';$('rootLabel').hidden=p==='sftp';$('remoteRoot').placeholder=p==='smb'?t('共享名稱，例如 Backup'):'/';$('protocolHint').textContent=p==='sftp'?t('獨立 TCP · 系統自動選路'):['http','https'].includes(p)?t('WebDAV 小檔案並行（最多 4 個）'):t('單一檔案串流 · 非 SFTP 多連線');proxyUI();keyUI();}
$('protocol').onchange=()=>{$('port').value=protocolPorts[$('protocol').value];$('remoteRoot').value='';if(nativeWindow==='connection')send('draftProtocol',{protocol:$('protocol').value});protocolUI();update();};
for(const el of document.querySelectorAll('[data-open]'))el.onclick=()=>send('toggle',{window:el.dataset.open});
$('forget').onclick=()=>send('forget');
function passwordHint(){$('password').placeholder=savedPassword?t('已儲存的密碼') : '';}
function clearSavedPassword() { savedPassword=false; $('password').value=''; passwordHint(); }
for(const id of ['host','port','user','remoteRoot','protocol','secondaryHost','secondaryPort'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{clearSavedPassword();if(savedProxyPassword)clearProxySecrets();});
$('password').addEventListener('input',()=>{savedPassword=false;passwordHint();});
for(const id of ['keyAuth','keyPath'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{clearSavedPassword();if(savedProxyPassword)clearProxySecrets();keyUI();});
$('chooseKey').onclick=()=>send('chooseKey');
function applyOptions(o){for(const id of ['up','down','chunk'])$(id).value=o[id];for(const id of ['verify','adaptive','serverHash','resume','pack'])$(id).checked=o[id]===true;}
$('advancedApply').onclick=()=>{
  const p=state.protocol;
  if(!validOptions()||(p==='sftp'&&(!$('secondaryPort').checkValidity()||!$('secondaryPort').value))){$('advancedNotice').textContent=t('請檢查 Port、連線數與 Chunk 大小。');return;}
  if(p!=='smb'&&$('proxyKind').value!=='direct'&&(!$('proxyPort').checkValidity()||!$('proxyPort').value||!$('proxyHost').value.trim())){$('advancedNotice').textContent=t('Proxy Host 或 Port 不合法。');return;}
  send('advancedApply',{secondaryHost:$('secondaryHost').value,secondaryPort:Number($('secondaryPort').value)||22,proxyKind:$('proxyKind').value,proxyHost:$('proxyHost').value,proxyPort:Number($('proxyPort').value)||1080,proxyUser:$('proxyUser').value,proxyPassword:$('proxyPassword').value,keepProxyPassword:savedProxyPassword&&!$('proxyPassword').value,...options()});
};
$('advancedReset').onclick=()=>send('advancedReset');
for(const id of ['up','down','chunk','verify','adaptive','serverHash','resume','pack','secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser','proxyPassword'])$(id).addEventListener('input',()=>{$('advancedNotice').textContent='';});
function send(action,extra={}){bridge?.postMessage({action,...extra});}
function options(){return {up:Number($('up').value),down:Number($('down').value),chunk:Number($('chunk').value),verify:$('verify').checked,adaptive:$('adaptive').checked,serverHash:$('serverHash').checked,resume:$('resume').checked,pack:$('pack').checked};}
function validOptions(){return ['up','down','chunk'].every(id=>$(id).checkValidity()&&$(id).value!=='');}
function transfer(side,paths=[...panes[side].selected],token=null,move=false){if(state.busy||!state.connected||!paths.length)return;send(side==='local'?'upload':'download',{paths,...(token?{dragToken:token,move:!!move}:{})});}
let logFollow=true; const logLines=[];
$('log').addEventListener('scroll',()=>{const el=$('log');if(el.clientHeight)logFollow=el.scrollHeight-el.scrollTop-el.clientHeight<24;});
window.addEventListener('ms-sftp-log-shown',()=>{const el=$('log');if(logFollow)el.scrollTop=el.scrollHeight;});
function appendLog(message,level='info',time=new Date().toLocaleTimeString('en-GB'),label=null){const log=$('log'), visible=log.clientHeight>0;const bottom=visible?log.scrollHeight-log.scrollTop-log.clientHeight<24:logFollow;const start=log.selectionStart,end=log.selectionEnd,top=log.scrollTop;const selecting=document.activeElement===log&&start!==end;logFollow=bottom&&!selecting;const line=`[${time}] [${label??t(level.toUpperCase())}] ${message}\n`;logLines.push(line);let removed=0;while(logLines.length>5000)removed+=logLines.shift().length;log.value=(removed?log.value.slice(removed):log.value)+line;if(visible){if(logFollow)log.scrollTop=log.scrollHeight;else{if(selecting)log.setSelectionRange(Math.max(0,start-removed),Math.max(0,end-removed));log.scrollTop=top;}}}
function update(){updateManagement();$('advancedApply').disabled=$('advancedReset').disabled=state.busy;for(const id of ['host','port','user','password','connect','protocol','remoteRoot','remember','secondaryHost','secondaryPort'])$(id).disabled=state.busy||state.connected;$('disconnect').disabled=state.busy||!state.connected;for(const id of ['localGo','localPath','up','down','chunk','verify','adaptive','serverHash','resume','pack'])$(id).disabled=state.busy;for(const id of ['remoteGo','remotePath'])$(id).disabled=state.busy||!state.connected;$('cancel').disabled=!state.cancellable;for(const id of ['up','down','chunk'])$(id).disabled=state.busy||!['sftp','http','https'].includes($('protocol').value);for(const id of ['adaptive','resume','pack'])$(id).disabled=state.busy||$('protocol').value!=='sftp';$('forget').disabled=state.busy||state.connected;$('locale').disabled=state.busy;for(const [side,id] of [['local','upload'],['remote','download']])$(id).disabled=state.busy||!state.connected||!panes[side].selected.size;for(const side of ['local','remote']){const folders=panes[side].entries.some(e=>e.directory&&panes[side].selected.has(e.path));$(side==='local'?'upload':'download').title=folders?t('資料夾僅透過程式內上傳或下載；不支援 Explorer 拖出。'):t(side==='local'?'上傳 →':'下載');}$('remoteUpload').disabled=state.busy||!state.connected;$('connection').textContent=state.connected?(state.busy?t('處理中'):t('已連線')):(state.busy?t('連線中…'):t('未連線'));$('connection').classList.toggle('online',state.connected);for(const side of ['local','remote'])for(const row of $(side+'Rows').rows){const entry=panes[side].entries[row.sectionRowIndex];if(entry)row.draggable=transferable(entry);}proxyUI();keyUI();}
let cacheStatus=null;
function renderCache(data=cacheStatus){cacheStatus=data;if(!data||data.unavailable){$('cacheUsage').textContent=t('暫存狀態無法取得');$('cacheAvailable').textContent='';$('cacheMeter').removeAttribute('value');return;}$('cacheUsage').textContent=t('{0} / {1}',fmt(data.used),fmt(data.limit));$('cacheAvailable').textContent=t('可用 {0}',fmt(data.available));$('cacheMeter').value=Math.min(100,data.used/data.limit*100);}
function fmt(n){if(n<0)return '—';if(n<1024)return `${n} B`;const units=['KiB','MiB','GiB','TiB'];let i=-1;do{n/=1024;i++;}while(n>=1024&&i<3);return `${n.toFixed(1)} ${units[i]}`;}
function publishSelection(side){if(nativeWindow===side)send("selection",{paths:[...panes[side].selected]});}
function highlight(side){const p=panes[side];for(const row of $(side+'Rows').rows)row.classList.toggle('selected',p.selected.has(row.dataset.path));update();publishSelection(side);}
let collator=new Intl.Collator(locale,{numeric:true,sensitivity:'base'});
function entryType(entry){return entry.directory?t('資料夾'):entry.regular?t('檔案'):t('其他');}
function modifiedValue(entry){const t=entry.modified?Date.parse(entry.modified):NaN;return Number.isFinite(t)?t:null;}
function formatModified(entry){const t=modifiedValue(entry);if(t===null)return '—';const d=new Date(t), pad=n=>String(n).padStart(2,'0');return `${d.getFullYear()}-${pad(d.getMonth()+1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;}
function sortedEntries(entries,key,descending){
  const value=e=>key==='modified'?modifiedValue(e):key==='size'?(e.directory||e.size<0?null:e.size):key==='type'?entryType(e):e.name;
  return [...entries].sort((a,b)=>{
    if(a.name==='..'||b.name==='..')return a.name==='..'?(b.name==='..'?0:-1):1;
    if(key==='name'&&a.directory!==b.directory)return a.directory?-1:1;
    const av=value(a),bv=value(b);
    if(av===null||bv===null){if(av!==bv)return av===null?1:-1;}
    else {const n=typeof av==='number'?av-bv:collator.compare(av,bv);if(n)return descending?-n:n;}
    return collator.compare(a.name,b.name)||collator.compare(a.path,b.path);
  });
}
function updateSortHeaders(side){const p=panes[side];for(const th of $(side+'Pane').querySelectorAll('th[data-sort]')){const active=th.dataset.sort===p.sort;th.setAttribute('aria-sort',active?(p.descending?'descending':'ascending'):'none');th.querySelector('.sort-arrow').textContent=active?(p.descending?'▼':'▲'):'↕';}}
for(const side of ['local','remote']){for(const th of $(side+'Pane').querySelectorAll('th[data-sort]'))th.querySelector('button').onclick=()=>{const p=panes[side];if(state.busy)return;const anchorPath=p.anchor===null?null:p.entries[p.anchor]?.path;const key=th.dataset.sort;p.descending=p.sort===key?!p.descending:true;p.sort=key;p.entries=sortedEntries(p.entries,p.sort,p.descending);p.anchor=anchorPath===null?null:p.entries.findIndex(e=>e.path===anchorPath);if(p.anchor===-1)p.anchor=null;drawRows(side);};updateSortHeaders(side);}
function renderPane({side,path,entries}){const p=panes[side];p.entries=sortedEntries(entries,p.sort,p.descending);p.selected.clear();p.anchor=null;$(side+'Path').value=path;$(side+'Count').textContent=t('{0} 項',entries.length);drawRows(side);}
function visibleName(name){return name.replace(/[\p{Cf}\p{Cc}\p{Zl}\p{Zp}]/gu,c=>`[U+${c.codePointAt(0).toString(16).toUpperCase().padStart(4,'0')}]`);}
function transferable(entry){return entry.name!=='..'&&(entry.directory?state.connected:entry.regular);}
function drawRows(side){const p=panes[side],tbody=$(side+'Rows');updateSortHeaders(side);tbody.replaceChildren();p.entries.forEach((entry,index)=>{const row=tbody.insertRow();row.dataset.path=entry.path;row.classList.toggle('selected',p.selected.has(entry.path));row.draggable=transferable(entry);const shown=visibleName(entry.name),suspicious=shown!==entry.name;for(const value of [(entry.directory?'▸  ':'·  ')+(suspicious?'⚠ ':'')+shown,entry.directory?'—':fmt(entry.size),entryType(entry),formatModified(entry)]){const cell=row.insertCell();cell.textContent=value;cell.title=value;if(suspicious&&cell.cellIndex===0){cell.classList.add('suspicious-name');const i=entry.name.lastIndexOf('.');cell.title=t('檔名包含不可見或方向控制字元：{0}',shown)+'\n'+t('實際副檔名：{0}',!entry.directory&&i>0?visibleName(entry.name.slice(i)):'—');}}
row.addEventListener('click',ev=>{if(state.busy)return;if(ev.shiftKey&&p.anchor!==null){p.selected.clear();for(const x of p.entries.slice(Math.min(p.anchor,index),Math.max(p.anchor,index)+1))if(transferable(x))p.selected.add(x.path);}else if(ev.ctrlKey||ev.metaKey){if(transferable(entry)){if(p.selected.has(entry.path))p.selected.delete(entry.path);else p.selected.add(entry.path);}p.anchor=index;}else{p.selected.clear();if(transferable(entry))p.selected.add(entry.path);p.anchor=index;}highlight(side);});
row.addEventListener('dblclick',()=>{if(!state.busy&&entry.directory)send(side,{path:entry.path});});
row.addEventListener('dragstart',ev=>{if(state.busy||(side==='remote'&&!state.connected)||!row.draggable){ev.preventDefault();return;}if(!p.selected.has(entry.path)){p.selected=new Set([entry.path]);highlight(side);}const folderSelection=p.entries.some(x=>x.directory&&p.selected.has(x.path));if(folderSelection&&!state.connected){ev.preventDefault();return;}if(!ev.altKey&&!folderSelection){ev.preventDefault();send('nativeDrag',{paths:[...p.selected]});return;}if(!state.connected){ev.preventDefault();return;}drag={side,paths:[...p.selected]};const payload=JSON.stringify({token:dragToken,side,paths:drag.paths});ev.dataTransfer.setData('application/x-ms-sftp',payload);ev.dataTransfer.effectAllowed='copy';});row.addEventListener('dragend',()=>{drag=null;for(const x of document.querySelectorAll('.dragover'))x.classList.remove('dragover');});});update();publishSelection(side);}
// Keep COPY at the browser/OLE layer even for Shift moves. Only the verified backend deletes.
const types=e=>Array.from(e.dataTransfer?.types||[]);
const externalFiles=e=>types(e).includes('Files')||Array.from(e.dataTransfer?.items||[]).some(x=>x.kind==='file')||!!e.dataTransfer?.files?.length;
const canDrop=()=>!state.busy&&state.connected;
const allowsCopy=e=>['all','uninitialized','copy','copyLink','copyMove'].includes(e.dataTransfer.effectAllowed);
function markDrop(pane,e,allowed){e.preventDefault();e.dataTransfer.dropEffect=allowed?'copy':'none';pane.classList.toggle('dragover',allowed);const hint=pane.querySelector('.drop-hint');if(hint){hint.dataset.defaultText??=hint.textContent;hint.textContent=allowed?(e.shiftKey?t('放開以確認安全移動或複製'):t('放開以複製 · 保留來源')):hint.dataset.defaultText;}}
function clearDrop(pane){pane.classList.remove('dragover');const hint=pane.querySelector('.drop-hint');if(hint?.dataset.defaultText)hint.textContent=hint.dataset.defaultText;}
function setupDrop(side){
  const pane=$(side+'Pane');
  const allowed=e=>canDrop()&&allowsCopy(e)&&types(e).includes('application/x-ms-sftp');
  pane.addEventListener('dragenter',e=>markDrop(pane,e,allowed(e)));
  pane.addEventListener('dragover',e=>markDrop(pane,e,allowed(e)));
  pane.addEventListener('dragleave',e=>{if(!(e.relatedTarget instanceof Node)||!pane.contains(e.relatedTarget))clearDrop(pane);});
  pane.addEventListener('drop',e=>{e.preventDefault();clearDrop(pane);if(!allowed(e))return;e.dataTransfer.dropEffect='copy';let payload=null;
    try{const raw=e.dataTransfer.getData('application/x-ms-sftp');payload=JSON.parse(raw);}catch{}
    if(payload&&payload.token===dragToken&&dragToken&&['local','remote'].includes(payload.side)&&payload.side!==side&&Array.isArray(payload.paths))transfer(payload.side,payload.paths,payload.token,e.shiftKey);
  });
}
// External Windows files: capture at the window, before inputs/rows/default browser handlers.
// Use FileList directly with the WebView2 additional-object bridge; never read file bytes in JS.
if(nativeWindow==='remote'){
  const pane=$('remotePane');
  for(const name of ['dragenter','dragover'])window.addEventListener(name,e=>{if(!externalFiles(e))return;e.stopImmediatePropagation();markDrop(pane,e,canDrop()&&allowsCopy(e));},true);
  window.addEventListener('dragleave',e=>{if(!e.relatedTarget)clearDrop(pane);},true);
  window.addEventListener('drop',e=>{
    if(!externalFiles(e))return;
    e.preventDefault();e.stopImmediatePropagation();clearDrop(pane);
    if(!canDrop()||!allowsCopy(e))return;
    e.dataTransfer.dropEffect='copy';
    try{const files=e.dataTransfer.files;if(!files.length)throw new Error(t('拖放未提供 File 物件'));if(typeof bridge?.postMessageWithAdditionalObjects!=='function')throw new Error(t('WebView2 Runtime 不支援 additional objects'));bridge.postMessageWithAdditionalObjects({action:'externalDrop',move:!!e.shiftKey},files);}
    catch(err){send('dropError',{message:String(err.message||err)});}
  },true);
}
for(const side of ['local','remote']){setupDrop(side);$(side+'Go').onclick=()=>send(side,{path:$(side+'Path').value});$(side+'Path').onkeydown=e=>{if(e.key==='Enter')$(side+'Go').click();};}window.addEventListener('dragover',e=>e.preventDefault());window.addEventListener('drop',e=>e.preventDefault());$('connect').onclick=()=>{
  if(!$('port').checkValidity()||!$('port').value){$('notice').textContent=t('請檢查 Port、連線數與 Chunk 大小。');return;}
  if($('protocol').value==='sftp'&&$('keyAuth').checked&&!$('keyPath').value.trim()){$('notice').textContent=t('請選擇本機 SSH 私鑰檔案。');return;}
  send('connect',{keyMode:$('protocol').value==='sftp'&&$('keyAuth').checked,keyPath:$('protocol').value==='sftp'&&$('keyAuth').checked?$('keyPath').value:'',host:$('host').value,port:Number($('port').value),user:$('user').value,password:$('password').value,useSavedPassword:savedPassword&&!$('password').value,protocol:$('protocol').value,root:$('remoteRoot').value,remember:$('remember').checked});
  lastNotice='';$('notice').textContent='';
};$('password').onkeydown=e=>{if(e.key==='Enter')$('connect').click();};$('disconnect').onclick=()=>send('disconnect');$('upload').onclick=()=>transfer('local');$('download').onclick=()=>{if(!state.busy&&state.connected&&panes.remote.selected.size)send('saveDownload',{paths:[...panes.remote.selected]});};$('cancel').onclick=()=>send('cancel');
function renderTraffic(data){const el=$('trafficStats');el.hidden=!data;if(!data){el.textContent='';return;}el.textContent=t('本檔資料：↑ {0} · ↓ {1} · 驗證 ↓ {2} · 重試 {3} 次（資料 {4}）',fmt(data.upload),fmt(data.download),fmt(data.verification),data.retries,fmt(data.retryBytes))+'\n'+t('本次程式工作階段：↑ {0} · ↓ {1}（含驗證 {2}）',fmt(data.sessionUp),fmt(data.sessionDown+data.sessionVerify),fmt(data.sessionVerify));}
function renderStats(data){renderTraffic(data.traffic);$('speed').textContent=`${data.speed.toFixed(2)} MiB/s · ${(data.speed*8*1048576/1e6).toFixed(1)} Mbps`;$('progress').value=data.percent;$('percent').textContent=`${data.percent.toFixed(1)}% · ${statusText(data.phase)}`;const body=$('workers');while(body.rows.length<data.workers.length){const r=body.insertRow();for(let i=0;i<4;i++)r.insertCell();}data.workers.forEach((w,i)=>[String(w.id).padStart(2,'0'),w.speed.toFixed(2),(w.bytes/1048576).toFixed(2),statusText(w.status)].forEach((v,j)=>body.rows[i].cells[j].textContent=v));}
bridge?.addEventListener('message',({data:{type,data}})=>{switch(type){case 'language':applyLanguage(data);break;case 'init':dragToken=data.dragToken;applyOptions(data.options);break;case 'advanced':if(nativeWindow==='advanced'){for(const id of ['secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser'])$(id).value=data[id];$('proxyPassword').value='';savedProxyPassword=data.hasProxyPassword===true;applyOptions(data.options);protocolUI();update();}break;case 'advancedStatus':$('advancedNotice').textContent=data.message;break;case 'clearSavedLogin':if(nativeWindow==='connection'&&savedPassword)clearSavedPassword();break;case 'keySelected':$('keyPath').value=data.path;clearSavedPassword();if(savedProxyPassword)clearProxySecrets();keyUI();break;case 'profile':if(nativeWindow==='connection'){for(const id of ['host','port','user','protocol'])$(id).value=data[id];$('remoteRoot').value=data.root;$('keyPath').value=data.keyPath||'';$('keyAuth').checked=!!data.keyPath;$('password').value='';savedPassword=data.hasSavedPassword===true;passwordHint();$('remember').checked=true;protocolUI();update();}break;case 'forgot':$('remember').checked=false;clearSavedPassword();clearProxySecrets();break;case 'notice':lastNotice='';$('notice').textContent=data.message;break;case 'windows':for(const el of document.querySelectorAll('[data-open]')){el.classList.toggle('is-open',!!data[el.dataset.open]);el.setAttribute('aria-pressed',String(!!data[el.dataset.open]));}break;case 'cache':renderCache(data);break;case 'state':state=data;if(nativeWindow==='advanced'){$('protocol').value=data.protocol;protocolUI();}update();break;case 'pane':renderPane(data);break;case 'clearPassword':clearSavedPassword();clearProxySecrets();break;case 'log':appendLog(data.message,data.level,data.time,data.label);break;case 'job':hasJob=true;lastStats=null;renderTraffic(null);$('job').textContent=`${data.up?'↑':'↓'} [${data.index}/${data.count}] ${data.name}`;$('progress').value=0;$('percent').textContent='0%';$('workers').replaceChildren();break;case 'stats':lastStats=data;renderStats(data);break;}});setupManagement();setupTransferDialogs();setupColumnResize();protocolUI();update();send('ready');

// The embedded connection page alone reports intrinsic layout size. Native
// code caps the request and stops auto-fitting after manual height resizing.
if(nativeWindow==='connection'&&bridge){
  let lastLayout='',pendingLayout=false;
  const measure=()=>{pendingLayout=false;const root=$('root');const height=Math.ceil(root.getBoundingClientRect().height);const key=height+':'+window.devicePixelRatio;if(height>0&&height<=4096&&key!==lastLayout){lastLayout=key;send('layout',{height});}};
  const schedule=()=>{if(!pendingLayout){pendingLayout=true;requestAnimationFrame(measure);}};
  const observer=new ResizeObserver(schedule);observer.observe($('root'));observer.observe(document.querySelector('[data-window=connection] .connection-card'));observer.observe(document.querySelector('.app-header'));document.fonts?.ready.then(schedule);
  window.addEventListener('resize',schedule);schedule();
}

function updateManagement(){for(const side of ['local','remote']){const pane=$(side+'Pane'),allowed=!state.busy&&(side==='local'||state.connected&&state.protocol==='sftp');const selected=panes[side].entries.filter(e=>panes[side].selected.has(e.path)&&e.name!=='..');for(const b of pane.querySelectorAll('[data-manage]')){const op=b.dataset.manage;b.disabled=!allowed||(op==='rename'?selected.length!==1:op==='copy'? !selected.length||selected.some(e=>e.directory):['cut','delete'].includes(op)?!selected.length:false);}$(side+'ManageConfirm').disabled=!allowed;}}
function setupManagement(){for(const side of ['local','remote']){const pane=$(side+'Pane'),input=$(side+'ManageName'),confirm=$(side+'ManageConfirm');let pending='';const paths=()=>[...panes[side].selected];const submit=()=>{if(!pending||!input.value)return;send('manage',{op:pending,paths:pending==='mkdir'?[]:paths(),name:input.value});pending='';input.hidden=confirm.hidden=true;};confirm.onclick=submit;input.onkeydown=e=>{if(e.key==='Enter')submit();if(e.key==='Escape'){pending='';input.hidden=confirm.hidden=true;}};for(const b of pane.querySelectorAll('[data-manage]'))b.onclick=()=>{const op=b.dataset.manage;if(op==='rename'||op==='mkdir'){pending=op;input.value=op==='rename'?panes[side].entries.find(e=>panes[side].selected.has(e.path))?.name||'':'';input.hidden=confirm.hidden=false;input.focus();input.select();}else{pending='';input.hidden=confirm.hidden=true;send('manage',{op,paths:op==='paste'?[]:paths()});}};}}
function setupColumnResize(){for(const table of document.querySelectorAll('.file-scroll table,.worker-scroll table')){const headers=[...table.querySelectorAll('thead th')];headers.forEach((th,i)=>{const handle=document.createElement('span');handle.className='column-resizer';handle.setAttribute('role','separator');handle.setAttribute('aria-orientation','vertical');th.append(handle);handle.addEventListener('pointerdown',e=>{if(e.button!==0)return;e.preventDefault();e.stopPropagation();const widths=headers.map(h=>h.getBoundingClientRect().width);if(widths.some(w=>w===0))return;headers.forEach((h,j)=>h.style.width=widths[j]+'px');table.style.width=widths.reduce((a,b)=>a+b,0)+'px';table.style.minWidth='0';const start=e.clientX;handle.setPointerCapture(e.pointerId);handle.onpointermove=m=>{const w=Math.max(65,widths[i]+m.clientX-start);th.style.width=w+'px';table.style.width=(widths.reduce((a,b)=>a+b,0)-widths[i]+w)+'px';};handle.onlostpointercapture=()=>{handle.onpointermove=null;};});handle.onclick=e=>e.stopPropagation();});}}

function setupTransferDialogs(){$('remoteUpload').onclick=()=>{if(!state.busy&&state.connected)send('pickUpload');};}
