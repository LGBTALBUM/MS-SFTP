'use strict';
const $=id=>document.getElementById(id), bridge=window.chrome?.webview;
const panes={local:{entries:[],selected:new Set(),anchor:null,sort:'name',descending:false},remote:{entries:[],selected:new Set(),anchor:null,sort:'name',descending:false}};
const nativeWindow=new URLSearchParams(location.search).get('window')||'connection';
document.body.dataset.native=nativeWindow;
for(const el of document.querySelectorAll('[data-window]'))el.hidden=el.dataset.window!==nativeWindow;
let state={busy:false,connected:false,cancellable:false,protocol:'sftp',directUrlActive:false}, drag=null, dragToken='';
let directHasProxy=false,lastPreviewStatus='',lastNetworkDiagnostics=null;
let previewZoom={kind:'',percent:100,width:0,height:0};
let locale='zh-TW', strings={}, lastStats=null, hasJob=false, lastNotice='', savedPassword=false, savedProxyPassword=false, profileItems=[];
document.documentElement.dataset.theme=matchMedia('(prefers-color-scheme: dark)').matches?'dark':'light';
const staticText=[], staticAttrs=[];
const walker=document.createTreeWalker(document.getElementById('root'),NodeFilter.SHOW_TEXT);
while(walker.nextNode()){const n=walker.currentNode; const key=n.nodeValue.trim();if(key && !n.parentElement.closest('select option, #connection, #job, #notice'))staticText.push([n,n.nodeValue,key]);}
for(const el of document.querySelectorAll('[aria-label],[title]'))for(const attr of ['aria-label','title'])if(el.hasAttribute(attr))staticAttrs.push([el,attr,el.getAttribute(attr)]);
function t(key,...args){return (strings[key]??key).replace(/\{(\d+)\}/g,(m,i)=>i<args.length?String(args[i]):m);}
function statusText(value){const prefix='Incomplete; temporary file may remain: ';if(value.startsWith(prefix))return t(prefix)+value.slice(prefix.length);if(value.startsWith('Chunk '))return t('Chunk {0}',value.slice(6));if(value.startsWith('Retry '))return t('Retry {0}',value.slice(6));if(value.endsWith(' stream'))return t('{0} stream',value.slice(0,-7));return t(value);}
function applyTheme(data){
  if(!['system','light','dark'].includes(data.mode))return;
  document.documentElement.dataset.theme=data.highContrast?'contrast':data.dark?'dark':'light';
  $('themeMode').value=data.mode;
}
$('themeMode').onchange=()=>{if(nativeWindow==='connection')send('theme',{mode:$('themeMode').value});};
function applyLanguage(data){locale=data.locale;strings=data.strings;document.documentElement.lang=locale;$('locale').value=locale;collator=new Intl.Collator(locale,{numeric:true,sensitivity:'base'});
  for(const [node,original,key] of staticText){if(Object.hasOwn(strings,key))node.nodeValue=original.replace(key,t(key));}
  for(const [el,attr,key] of staticAttrs)el.setAttribute(attr,t(key));
  for(const [value,key] of [['system','跟隨系統'],['light','淺色'],['dark','深色']])$('themeMode').querySelector('option[value='+value+']').textContent=t(key);
  $('directHash').placeholder=t('選填');
  for(const side of ['local','remote']){const hint=$(side+'Pane').querySelector('.drop-hint');hint.textContent=t(side==='local'?'拖入遠端檔案以下載 · 保留來源':'拖入本機列表或檔案總管以上傳 · Shift 確認移動');delete hint.dataset.defaultText;$(side+'Count').textContent=t('{0} 項',panes[side].entries.length);if(panes[side].entries.length){const p=panes[side],anchor=p.anchor===null?null:p.entries[p.anchor]?.path;p.entries=sortedEntries(p.entries,p.sort,p.descending);p.anchor=anchor===null?null:p.entries.findIndex(e=>e.path===anchor);if(p.anchor===-1)p.anchor=null;drawRows(side);}}
  if(!hasJob)$('job').textContent=t('尚無傳輸任務');if(lastStats)renderStats(lastStats);if(lastNetworkDiagnostics)renderNetworkDiagnostics(lastNetworkDiagnostics);if(lastNotice==='invalidOptions')$('notice').textContent=t('請檢查 Port、連線數與 Chunk 大小。');passwordHint();if(nativeWindow==='connection')renderProfiles({items:profileItems,selectedId:$('savedProfile').value});protocolUI();update();renderCache();if(nativeWindow==='preview'&&lastPreviewStatus)$('previewStatus').textContent=t(lastPreviewStatus);
}
$('locale').onchange=()=>send('language',{locale:$('locale').value});
const protocolPorts={sftp:22,smb:445,ftp:21,ftps:21,https:443,http:80};
function proxyUI(){const smb=$('protocol').value==='smb';const active=!smb&&$('proxyKind').value!=='direct';$('proxyFields').hidden=!active;$('proxyKind').options[0].textContent=t('直接連線');$('proxyHint').textContent=smb?t('SMB 由 Windows 網路堆疊管理。'):active?t('所有檔案連線均使用所選 Proxy；失敗不會改為直連。'):t('不使用 Proxy');$('proxyPassword').placeholder=savedProxyPassword?t('已儲存的密碼'):'';$('proxyKind').disabled=smb||state.busy||state.connected;for(const id of ['proxyHost','proxyPort','proxyUser','proxyPassword'])$(id).disabled=!active||state.busy||state.connected;}
function clearProxySecrets(){savedProxyPassword=false;$('proxyPassword').value='';$('proxyPassword').placeholder='';}
$('proxyKind').onchange=()=>{if(savedPassword)clearSavedPassword();clearProxySecrets();$('proxyPort').value=$('proxyKind').value==='http'?8080:1080;proxyUI();};
for(const id of ['proxyHost','proxyPort','proxyUser'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{if(savedPassword)clearSavedPassword();clearProxySecrets();});
$('proxyPassword').addEventListener('input',()=>{savedProxyPassword=false;proxyUI();});
function keyUI(){const enabled=$('protocol').value==='sftp'&&$('keyAuth').checked;$('keyFields').hidden=$('protocol').value!=='sftp';$('keyPathLabel').hidden=$('chooseKey').hidden=!enabled;$('keyAuth').disabled=state.busy||state.connected;for(const id of ['keyPath','chooseKey'])$(id).disabled=!enabled||state.busy||state.connected;$('passwordLabel').textContent=enabled?t('私鑰通行片語（選填）'):'Password';}
function protocolUI(){const p=$('protocol').value;$('secondaryGroup').hidden=p!=='sftp';$('proxyGroup').hidden=p==='smb';$('secondaryFields').hidden=p!=='sftp';$('rootLabel').hidden=p==='sftp';$('remoteRoot').placeholder=p==='smb'?t('共享名稱，例如 Backup'):'/';$('protocolHint').textContent=p==='sftp'?t('獨立 TCP · 端點自動調度'):['http','https'].includes(p)?t('WebDAV 小檔案並行（最多 4 個）'):t('單一檔案串流 · 非 SFTP 多連線');proxyUI();keyUI();}
$('protocol').onchange=()=>{$('port').value=protocolPorts[$('protocol').value];$('remoteRoot').value='';if(nativeWindow==='connection')send('draftProtocol',{protocol:$('protocol').value});protocolUI();update();};
for(const el of document.querySelectorAll('[data-open]'))el.onclick=()=>send('toggle',{window:el.dataset.open});
function renderProfiles(data){
  profileItems=Array.isArray(data.items)?data.items:[];
  const select=$('savedProfile');const empty=document.createElement('option');empty.value='';empty.textContent=t('新增連線');
  const entries=profileItems.map(p=>{const option=document.createElement('option');option.value=p.id;
    const host=p.host.includes(':')?'['+p.host+']':p.host;
    option.textContent=p.protocol.toUpperCase()+' · '+p.user+'@'+host+':'+p.port+(p.root&&p.protocol!=='sftp'?' · '+p.root:'');return option;});
  select.replaceChildren(empty,...entries);select.value=data.selectedId||'';update();
}
function resetProfile(){
  $('savedProfile').value='';$('protocol').value='sftp';$('port').value=22;
  for(const id of ['host','user','remoteRoot','keyPath'])$(id).value='';
  $('keyAuth').checked=false;$('remember').checked=true;clearSavedPassword();
  $('notice').textContent='';protocolUI();update();
}
$('savedProfile').onchange=()=>{if(state.busy||state.connected)return;clearSavedPassword();send('selectProfile',{profileId:$('savedProfile').value});update();};
$('forget').onclick=()=>{if(!state.busy&&!state.connected&&$('savedProfile').value)send('forget',{profileId:$('savedProfile').value});};
$('downloadUrl').onclick=()=>{if(!state.busy||state.directUrlActive)send('downloadUrl');};
function passwordHint(){$('password').placeholder=savedPassword?t('已儲存的密碼') : '';}
function clearSavedPassword() { savedPassword=false; $('password').value=''; passwordHint(); }
for(const id of ['host','port','user','remoteRoot','protocol','secondaryHost','secondaryPort'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{clearSavedPassword();if(nativeWindow==='connection'){$('savedProfile').value='';update();}if(savedProxyPassword)clearProxySecrets();});
$('password').addEventListener('input',()=>{savedPassword=false;passwordHint();});
for(const id of ['keyAuth','keyPath'])for(const ev of ['input','change'])$(id).addEventListener(ev,()=>{clearSavedPassword();if(nativeWindow==='connection'){$('savedProfile').value='';update();}if(savedProxyPassword)clearProxySecrets();keyUI();});
$('chooseKey').onclick=()=>send('chooseKey');
function verificationMode(o){return !o.verify?'off':!o.serverHash?'readback':o.autoHash?'auto':'server';}
function verificationFlags(mode){return {verify:mode!=='off',serverHash:mode==='server'||mode==='auto',autoHash:mode==='auto'};}
function applyOptions(o){for(const id of ['up','down','chunk'])$(id).value=o[id];for(const id of ['adaptive','resume','pack'])$(id).checked=o[id]===true;$('verificationMode').value=verificationMode(o);}
$('advancedApply').onclick=()=>{
  const p=state.protocol;
  const secondaryHost=$('secondaryHost').value.trim(),secondaryPort=$('secondaryPort');
  const proxyKind=$('proxyKind').value,proxyPort=$('proxyPort');
  const secondaryActive=p==='sftp'&&secondaryHost!=='';
  const proxyActive=p!=='smb'&&proxyKind!=='direct';
  // An inactive route must never block saving independent transfer preferences.
  // Blank active SFTP port means 22; an explicitly malformed number is rejected.
  if(!validOptions()||(!state.connected&&secondaryActive&&!secondaryPort.checkValidity())){$('advancedNotice').textContent=t('請檢查 Port、連線數與 Chunk 大小。');return;}
  if(!state.connected&&proxyActive&&(!proxyPort.checkValidity()||!proxyPort.value||!$('proxyHost').value.trim())){$('advancedNotice').textContent=t('Proxy Host 或 Port 不合法。');return;}
  send('advancedApply',{secondaryHost:secondaryActive?secondaryHost:'',secondaryPort:secondaryActive&&secondaryPort.value!==''?Number(secondaryPort.value):22,proxyKind,proxyHost:$('proxyHost').value,proxyPort:proxyActive&&proxyPort.value!==''?Number(proxyPort.value):1080,proxyUser:$('proxyUser').value,proxyPassword:$('proxyPassword').value,keepProxyPassword:savedProxyPassword&&!$('proxyPassword').value,...options()});
};
$('advancedReset').onclick=()=>send('advancedReset');
$('networkDiscover').onclick=()=>requestNetworkDiagnostics(false);
$('networkProbe').onclick=()=>requestNetworkDiagnostics(true);
$('networkSwitchName').oninput=()=>{if(!state.networkAdapterNoExternal&&state.networkAdapterBlockedSwitch&&state.networkAdapterBlockedSwitch!==$('networkSwitchName').value.trim())$('networkAdapterStatus').textContent='';updateNetworkButtons();};
$('networkAdapterStart').onclick=()=>{if(nativeWindow==='advanced'&&!state.busy&&!state.networkAdapterNoExternal&&$('networkSwitchName').value.trim()&&state.networkAdapterBlockedSwitch!==$('networkSwitchName').value.trim())send('networkAdapterStart',{switchName:$('networkSwitchName').value.trim()});};
$('networkAdapterStop').onclick=()=>{if(nativeWindow==='advanced'&&!state.busy&&state.networkAdapterActive)send('networkAdapterStop');};
$('networkAdapterCleanup').onclick=()=>{if(nativeWindow==='advanced'&&!state.busy&&(state.networkAdapterStale||0)>0)send('networkAdapterCleanup');};

for(const id of ['up','down','chunk','verificationMode','adaptive','resume','pack','secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser','proxyPassword'])$(id).addEventListener('input',()=>{$('advancedNotice').textContent='';});
function send(action,extra={}){bridge?.postMessage({action,...extra});}
function options(){return {up:Number($('up').value),down:Number($('down').value),chunk:Number($('chunk').value),...verificationFlags($('verificationMode').value),adaptive:$('adaptive').checked,resume:$('resume').checked,pack:$('pack').checked};}
function validOptions(){return ['up','down','chunk'].every(id=>$(id).checkValidity()&&$(id).value!=='');}
function transfer(side,paths=[...panes[side].selected],token=null,move=false){if(state.busy||!state.connected||!paths.length)return;send(side==='local'?'upload':'download',{paths,...(token?{dragToken:token,move:!!move}:{})});}
let logFollow=true; const logLines=[];
$('log').addEventListener('scroll',()=>{const el=$('log');if(el.clientHeight)logFollow=el.scrollHeight-el.scrollTop-el.clientHeight<24;});
window.addEventListener('ms-sftp-log-shown',()=>{const el=$('log');if(logFollow)el.scrollTop=el.scrollHeight;});
function appendLog(message,level='info',time=new Date().toLocaleTimeString('en-GB'),label=null){const log=$('log'), visible=log.clientHeight>0;const bottom=visible?log.scrollHeight-log.scrollTop-log.clientHeight<24:logFollow;const start=log.selectionStart,end=log.selectionEnd,top=log.scrollTop;const selecting=document.activeElement===log&&start!==end;logFollow=bottom&&!selecting;const line=`[${time}] [${label??t(level.toUpperCase())}] ${message}\n`;logLines.push(line);let removed=0;while(logLines.length>5000)removed+=logLines.shift().length;log.value=(removed?log.value.slice(removed):log.value)+line;if(visible){if(logFollow)log.scrollTop=log.scrollHeight;else{if(selecting)log.setSelectionRange(Math.max(0,start-removed),Math.max(0,end-removed));log.scrollTop=top;}}}
function update(){updateNetworkButtons();updateManagement();updateQuickLook();updateDirect();$('downloadUrl').disabled=state.busy&&!state.directUrlActive;$('advancedApply').disabled=$('advancedReset').disabled=state.busy;for(const id of ['host','port','user','password','connect','protocol','remoteRoot','remember','secondaryHost','secondaryPort'])$(id).disabled=state.busy||state.connected;$('disconnect').disabled=state.busy||!state.connected;for(const id of ['localGo','localPath','up','down','chunk','verificationMode','adaptive','resume','pack'])$(id).disabled=state.busy;for(const id of ['remoteGo','remotePath'])$(id).disabled=state.busy||!state.connected;$('cancel').disabled=!state.cancellable;for(const id of ['up','down','chunk'])$(id).disabled=state.busy||!['sftp','http','https'].includes($('protocol').value);for(const id of ['adaptive','resume','pack'])$(id).disabled=state.busy||$('protocol').value!=='sftp';$('savedProfile').disabled=state.busy||state.connected;$('forget').disabled=state.busy||state.connected||!$('savedProfile').value;$('locale').disabled=state.busy;for(const [side,id] of [['local','upload'],['remote','download']])$(id).disabled=state.busy||!state.connected||!panes[side].selected.size;for(const side of ['local','remote']){const folders=panes[side].entries.some(e=>e.directory&&panes[side].selected.has(e.path));$(side==='local'?'upload':'download').title=folders?t('資料夾僅透過程式內上傳或下載；不支援 Explorer 拖出。'):t(side==='local'?'上傳 →':'下載');}$('remoteUpload').disabled=state.busy||!state.connected;$('connection').textContent=state.connected?(state.busy?t('處理中'):t('已連線')):(state.busy?t('連線中…'):t('未連線'));$('connection').classList.toggle('online',state.connected);for(const side of ['local','remote'])for(const row of $(side+'Rows').rows){const entry=panes[side].entries[row.sectionRowIndex];if(entry)row.draggable=transferable(entry);}proxyUI();keyUI();}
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
for(const side of ['local','remote']){for(const th of $(side+'Pane').querySelectorAll('th[data-sort]'))th.querySelector('button').onclick=()=>{const p=panes[side];const anchorPath=p.anchor===null?null:p.entries[p.anchor]?.path;const key=th.dataset.sort;p.descending=p.sort===key?!p.descending:true;p.sort=key;p.entries=sortedEntries(p.entries,p.sort,p.descending);p.anchor=anchorPath===null?null:p.entries.findIndex(e=>e.path===anchorPath);if(p.anchor===-1)p.anchor=null;drawRows(side);};updateSortHeaders(side);}
// Selection is UI state only, independent of the immutable active transfer jobs.
function replacePaneEntries(p,path,entries){
  const same=p.path===path,anchorPath=same&&p.anchor!==null?p.entries[p.anchor]?.path:null;
  p.path=path;p.entries=sortedEntries(entries,p.sort,p.descending);
  const valid=new Set(p.entries.filter(transferable).map(e=>e.path));
  p.selected=new Set(same?[...p.selected].filter(x=>valid.has(x)):[]);
  p.anchor=anchorPath==null?null:p.entries.findIndex(e=>e.path===anchorPath);
  if(p.anchor===-1)p.anchor=null;
}
function renderPane({side,path,entries}){const p=panes[side];replacePaneEntries(p,path,entries);$(side+'Path').value=path;$(side+'Count').textContent=t('{0} 項',entries.length);drawRows(side);}
function visibleName(name){return name.replace(/[\p{Cf}\p{Cc}\p{Zl}\p{Zp}]/gu,c=>`[U+${c.codePointAt(0).toString(16).toUpperCase().padStart(4,'0')}]`);}
function transferable(entry){return entry.name!=='..'&&(entry.directory?state.connected:entry.regular);}
function selectPaneEntry(p,index,ev){const entry=p.entries[index];if(ev.shiftKey&&p.anchor!==null){p.selected.clear();for(const x of p.entries.slice(Math.min(p.anchor,index),Math.max(p.anchor,index)+1))if(transferable(x))p.selected.add(x.path);}else if(ev.ctrlKey||ev.metaKey){if(transferable(entry)){if(p.selected.has(entry.path))p.selected.delete(entry.path);else p.selected.add(entry.path);}p.anchor=index;}else{p.selected.clear();if(transferable(entry))p.selected.add(entry.path);p.anchor=index;}}
function drawRows(side){const p=panes[side],tbody=$(side+'Rows');updateSortHeaders(side);tbody.replaceChildren();p.entries.forEach((entry,index)=>{const row=tbody.insertRow();row.dataset.path=entry.path;row.tabIndex=-1;row.classList.toggle('selected',p.selected.has(entry.path));row.draggable=transferable(entry);const shown=visibleName(entry.name),suspicious=shown!==entry.name;for(const value of [(entry.directory?'▸  ':'·  ')+(suspicious?'⚠ ':'')+shown,entry.directory?'—':fmt(entry.size),entryType(entry),formatModified(entry)]){const cell=row.insertCell();cell.textContent=value;cell.title=value;if(suspicious&&cell.cellIndex===0){cell.classList.add('suspicious-name');const i=entry.name.lastIndexOf('.');cell.title=t('檔名包含不可見或方向控制字元：{0}',shown)+'\n'+t('實際副檔名：{0}',!entry.directory&&i>0?visibleName(entry.name.slice(i)):'—');}}
row.addEventListener('click',ev=>{row.focus({preventScroll:true});selectPaneEntry(p,index,ev);highlight(side);});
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
  send('connect',{keyMode:$('protocol').value==='sftp'&&$('keyAuth').checked,keyPath:$('protocol').value==='sftp'&&$('keyAuth').checked?$('keyPath').value:'',host:$('host').value,port:Number($('port').value),user:$('user').value,password:$('password').value,useSavedPassword:savedPassword&&!$('password').value,profileId:$('savedProfile').value,protocol:$('protocol').value,root:$('remoteRoot').value,remember:$('remember').checked});
  lastNotice='';$('notice').textContent='';
};$('password').onkeydown=e=>{if(e.key==='Enter')$('connect').click();};$('disconnect').onclick=()=>send('disconnect');$('upload').onclick=()=>transfer('local');$('download').onclick=()=>{if(!state.busy&&state.connected&&panes.remote.selected.size)send('saveDownload',{paths:[...panes.remote.selected]});};$('cancel').onclick=()=>requestCancel(false);
function renderTraffic(data){const el=$('trafficStats');el.hidden=!data;if(!data){el.textContent='';return;}el.textContent=t('本檔資料：↑ {0} · ↓ {1} · 驗證 ↓ {2} · 重試 {3} 次（資料 {4}）',fmt(data.upload),fmt(data.download),fmt(data.verification),data.retries,fmt(data.retryBytes))+'\n'+t('本次程式工作階段：↑ {0} · ↓ {1}（含驗證 {2}）',fmt(data.sessionUp),fmt(data.sessionDown+data.sessionVerify),fmt(data.sessionVerify));}
let skipArmed=null;
function clearTransferControls(){
  skipArmed=null;$('resetConnections').disabled=true;$('skipVerification').disabled=true;
  $('skipVerification').textContent=t('跳過驗證');
}
$('resetConnections').onclick=()=>{
  if(lastStats?.canReset&&lastStats.controlId&&!$('resetConnections').disabled){
    send('resetConnections',{controlId:lastStats.controlId});$('resetConnections').disabled=true;
  }
};
$('skipVerification').onclick=()=>{
  if(!lastStats?.canSkip||!lastStats.controlId||$('skipVerification').disabled)return;
  if(skipArmed!==lastStats.controlId){skipArmed=lastStats.controlId;$('skipVerification').textContent=t('確認跳過驗證');return;}
  send('skipVerification',{controlId:lastStats.controlId});clearTransferControls();
};
function setTransferView(mode){
  if(!['table','grid','lines','simple'].includes(mode))return;
  const view=$('workerView');view.dataset.view=mode;view.hidden=mode==='simple';
  for(const button of document.querySelectorAll('[data-transfer-view]'))button.setAttribute('aria-pressed',String(button.dataset.transferView===mode));
}
function setupTransferViews(){
  for(const button of document.querySelectorAll('[data-transfer-view]'))button.onclick=()=>setTransferView(button.dataset.transferView);
}
function renderWorkerRows(workers){
  const body=$('workers'),peak=workers.reduce((max,w)=>Math.max(max,w.speed),0);
  while(body.rows.length>workers.length)body.deleteRow(-1);
  while(body.rows.length<workers.length){const r=body.insertRow();for(let i=0;i<4;i++)r.insertCell();}
  const labels=['Worker','速率 (MiB/s)','已傳輸 (MiB)','狀態'].map(x=>t(x));
  workers.forEach((w,i)=>{
    const cells=body.rows[i].cells;
    [String(w.id).padStart(2,'0')+([1,2].includes(w.path)?' · P'+w.path:''),w.speed.toFixed(2),(w.bytes/1048576).toFixed(2),statusText(w.status)].forEach((v,j)=>{
      cells[j].textContent=v;cells[j].dataset.label=labels[j];cells[j].title=v;
    });
    cells[1].style.setProperty('--worker-rate', (peak>0?Math.max(0,Math.min(100,w.speed/peak*100)):0)+'%');
  });
}
function renderVerification(data){
  const el=$('verificationProgress'),bar=$('verificationBar');
  el.hidden=!data;if(!data)return;
  const keys={local:'本機 SHA-256 計算',readback:'遠端完整回讀驗證',server:'等待伺服器端 SHA-256',batch:'小檔案驗證中'};
  $('verificationLabel').textContent=t(keys[data.kind]||'SHA-256 驗證');
  if(data.kind==='server'||data.kind==='batch'){
    bar.removeAttribute('value');
    $('verificationPercent').textContent=data.kind==='batch'?t('{0} / {1} 個 Worker',data.done,data.total):'';
  }else{
    const pct=data.total>0?Math.max(0,Math.min(100,data.done/data.total*100)):0;
    bar.value=pct;$('verificationPercent').textContent=pct.toFixed(1)+'%';
  }
}
function updateNetworkButtons(){
  const adapterStatus=$('networkAdapterStatus');
  if(adapterStatus&&(state.networkAdapterNoExternal||state.networkAdapterBlockedSwitch===$('networkSwitchName')?.value.trim())&&state.networkAdapterBlockedMessage)adapterStatus.textContent=t(state.networkAdapterBlockedMessage);
  if(adapterStatus&&!adapterStatus.textContent){
    if(state.networkAdapterActive)adapterStatus.textContent=t('臨時介面仍由目前的 MS-SFTP 程序管理；關閉程式時會嘗試移除。');
    else if(state.networkAdapterOwnedElsewhere)adapterStatus.textContent=t('目前有另一個 MS-SFTP 程序正在使用臨時網路介面。');
    else if((state.networkAdapterStale||0)>0)adapterStatus.textContent=t('偵測到上一輪留下的臨時介面，請先清理後再建立。');
  }
  $('networkDiscover').disabled=state.busy;
  $('networkProbe').disabled=state.busy||state.networkProbeAvailable!==true;
  const adapterStart=$('networkAdapterStart'),adapterStop=$('networkAdapterStop'),adapterCleanup=$('networkAdapterCleanup'),switchName=$('networkSwitchName');
  if(adapterStart)adapterStart.disabled=state.busy||state.networkAdapterActive===true||state.networkAdapterOwnedElsewhere===true||(state.networkAdapterStale||0)>0||state.networkAdapterNoExternal===true||state.networkAdapterBlockedSwitch===switchName?.value.trim()||!switchName?.value.trim();
  if(adapterStop)adapterStop.disabled=state.busy||state.networkAdapterActive!==true;
  if(adapterCleanup)adapterCleanup.disabled=state.busy||(state.networkAdapterStale||0)===0;
}
function requestNetworkDiagnostics(probe){
  if(nativeWindow!=='advanced'||state.busy||(probe&&!state.networkProbeAvailable))return;
  lastNetworkDiagnostics=null;$('networkSummary').textContent=t('正在診斷網路…');
  $('networkResults').hidden=true;$('networkResults').textContent='';
  $('networkDiscover').disabled=$('networkProbe').disabled=true;
  send(probe?'networkProbe':'networkDiscover');
}
function renderNetworkDiagnostics(data){
  lastNetworkDiagnostics=data;
  const summary=$('networkSummary'),results=$('networkResults');
  results.hidden=true;results.textContent='';
  if(data.error){summary.textContent=t(data.error);updateNetworkButtons();return;}
  const inventory=data.inventory, rows=inventory.addresses||[], candidates=rows.filter(a=>a.candidate);
  const groups=new Set(candidates.filter(a=>a.family===6).map(a=>a.prefixGroup));
  summary.textContent=t('{0} 個候選（IPv6 {1}／IPv4 {2}）；IPv6 /64 群組 {3}',candidates.length,candidates.filter(a=>a.family===6).length,candidates.filter(a=>a.family===4).length,groups.size);
  const lines=rows.map(a=>[a.candidate?'✓':'–',a.interfaceName+' #'+a.interfaceIndex+' ('+(a.interfaceUp?'Up':'Down')+')',a.ip+'/'+a.prefixLength,a.kind,a.state,a.origin,a.prefixGroup,...(a.gateways.length?['GW '+a.gateways.join(', ')]:[])].join(' · '));
  if(data.capturedAt)lines.unshift(new Date(data.capturedAt).toLocaleString(locale),'');
  if(inventory.unreadableInterfaces)lines.push(t('無法讀取 {0} 個介面。',inventory.unreadableInterfaces));
  if(inventory.truncated)lines.push(t('結果已達顯示上限。'));
  if(data.report){
    lines.push('',t('TCP 探測（未驗證 WAN 或 SSH 身分）'));
    for(const p of data.report.results)lines.push(p.source+' → '+p.target+' ['+p.destination+']:'+p.port+' · '+p.status+(p.milliseconds==null?'':' · '+p.milliseconds.toFixed(1)+' ms'));
    if(!data.report.results.length)lines.push(t('沒有相容的來源位址與目的位址。'));
    if(data.report.unresolved.length)lines.push(t('無法解析端點：{0}',data.report.unresolved.join(', ')));
    if(data.report.truncated)lines.push(t('結果已達顯示上限。'));
  }
  results.textContent=lines.join('\n');results.hidden=false;updateNetworkButtons();
}
function renderPaths(paths){
  const el=$('pathStats');el.hidden=!Array.isArray(paths)||paths.length!==2;
  el.textContent=el.hidden?'':t('自動端點調度')+'\n'+paths.map(p=>t('{0} · {1} 個 Worker · {2} MiB/s',p.id===1?t('P1 · Primary'):t('P2 · Auxiliary'),p.active,p.speed.toFixed(2))).join('\n');
}
function renderStats(data){lastStats=data;renderVerification(data.verificationProgress);renderPaths(data.paths);
  if(!data.canSkip||skipArmed!==data.controlId){skipArmed=null;$('skipVerification').textContent=t('跳過驗證');}
  $('resetConnections').disabled=!data.canReset||!data.controlId;
  $('skipVerification').disabled=!data.canSkip||!data.controlId;renderTraffic(data.traffic);$('speed').textContent=`${data.speed.toFixed(2)} MiB/s · ${(data.speed*8*1048576/1e6).toFixed(1)} Mbps`;$('progress').value=data.percent;$('percent').textContent=`${data.percent.toFixed(1)}% · ${statusText(data.phase)}`;renderWorkerRows(data.workers);}

bridge?.addEventListener('message',({data:{type,data}})=>{switch(type){case 'language':applyLanguage(data);break;case 'theme':applyTheme(data);break;case 'preview':if(nativeWindow==='preview')renderPreview(data);break;case 'urlOptions':if(nativeWindow==='url'){for(const [id,key] of [['directWorkers','down'],['directChunk','chunk']])$(id).value=data[key];$('directResume').checked=data.resume===true;$('directVerify').checked=data.verify===true;directHasProxy=data.hasProxy===true;updateDirect();}break;case 'urlProxy':directHasProxy=data.hasProxy===true;updateDirect();break;case 'urlNotice':$('directNotice').textContent=data.message;break;case 'urlAccepted':$('directUrl').value='';$('directHash').value='';$('directNotice').textContent='';break;case 'init':dragToken=data.dragToken;applyOptions(data.options);break;case 'advanced':if(nativeWindow==='advanced'){for(const id of ['secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser'])$(id).value=data[id];if(!data.secondaryHost)$('secondaryPort').value='';$('proxyPassword').value='';savedProxyPassword=data.hasProxyPassword===true;applyOptions(data.options);protocolUI();update();}break;case 'networkDiagnostics':if(nativeWindow==='advanced')renderNetworkDiagnostics(data);break;case 'networkAdapterStatus':if(nativeWindow==='advanced'){$('networkAdapterStatus').textContent=t(data.message);state.networkAdapterActive=data.active===true;state.networkAdapterStale=data.stale||0;updateNetworkButtons();}break;case 'advancedStatus':$('advancedNotice').textContent=data.message;break;case 'clearSavedLogin':if(nativeWindow==='connection'&&savedPassword)clearSavedPassword();break;case 'keySelected':$('keyPath').value=data.path;clearSavedPassword();if(savedProxyPassword)clearProxySecrets();keyUI();break;case 'profiles':if(nativeWindow==='connection')renderProfiles(data);break;case 'newProfile':if(nativeWindow==='connection')resetProfile();break;case 'profile':if(nativeWindow==='connection'){$('savedProfile').value=data.id;for(const id of ['host','port','user','protocol'])$(id).value=data[id];$('remoteRoot').value=data.root;$('keyPath').value=data.keyPath||'';$('keyAuth').checked=!!data.keyPath;$('password').value='';savedPassword=data.hasSavedPassword===true;passwordHint();$('remember').checked=true;$('notice').textContent=data.routeChanged?t('進階連線路徑已變更，請重新輸入密碼。'):'';protocolUI();update();}break;case 'forgot':if(nativeWindow==='connection'){clearSavedPassword();$('savedProfile').value='';$('remember').checked=false;update();}break;case 'notice':lastNotice='';$('notice').textContent=data.message;break;case 'windows':for(const el of document.querySelectorAll('[data-open]')){el.classList.toggle('is-open',!!data[el.dataset.open]);el.setAttribute('aria-pressed',String(!!data[el.dataset.open]));}break;case 'cache':renderCache(data);break;case 'state':state=data;if(!data.busy||!data.cancellable){clearTransferControls();if(!data.busy){if(lastStats)lastStats.verificationProgress=null;renderVerification(null);}}if(nativeWindow==='advanced'){$('protocol').value=data.protocol;protocolUI();}update();break;case 'pane':renderPane(data);break;case 'clearPassword':clearSavedPassword();clearProxySecrets();break;case 'log':appendLog(data.message,data.level,data.time,data.label);break;case 'job':clearTransferControls();hasJob=true;lastStats=null;renderTraffic(null);renderVerification(null);renderPaths(null);$('job').textContent=`${data.up?'↑':'↓'} [${data.index}/${data.count}] ${data.name}`;$('progress').value=0;$('percent').textContent='0%';$('workers').replaceChildren();break;case 'stats':lastStats=data;renderStats(data);break;}});setupManagement();setupTransferDialogs();setupColumnResize();setupTransferViews();setupQuickLook();protocolUI();update();send('ready');

// The embedded connection page alone reports intrinsic layout size. Native
// code caps the request and stops auto-fitting after manual height resizing.
if(nativeWindow==='connection'&&bridge){
  let lastLayout='',pendingLayout=false;
  const measure=()=>{pendingLayout=false;const root=$('root');const height=Math.ceil(root.getBoundingClientRect().height);const key=height+':'+window.devicePixelRatio;if(height>0&&height<=4096&&key!==lastLayout){lastLayout=key;send('layout',{height});}};
  const schedule=()=>{if(!pendingLayout){pendingLayout=true;requestAnimationFrame(measure);}};
  const observer=new ResizeObserver(schedule);observer.observe($('root'));observer.observe(document.querySelector('[data-window=connection] .connection-card'));observer.observe(document.querySelector('.app-header'));document.fonts?.ready.then(schedule);
  window.addEventListener('resize',schedule);schedule();
}

function requestCancel(direct){
  if(!state.cancellable||!state.cancelId||(direct&&!state.directUrlActive))return;
  send('cancel',{cancelId:state.cancelId});
}
function updateDirect(){
  for(const id of ['directUrl','directHash','directWorkers','directChunk','directResume','directVerify','directStart'])$(id).disabled=state.busy;
  $('directProxy').disabled=state.busy||!directHasProxy;
  if(!directHasProxy)$('directProxy').checked=false;
  $('directCancel').disabled=!(state.directUrlActive&&state.cancellable);
}
function startDirect(){
  if(nativeWindow!=='url'||state.busy)return;
  const url=$('directUrl').value.trim(),sha256=$('directHash').value.trim();
  if(!url||!$('directWorkers').checkValidity()||!$('directWorkers').value||!$('directChunk').checkValidity()||!$('directChunk').value){
    $('directNotice').textContent=t('請檢查 URL、連線數與 Chunk 大小。');return;
  }
  if(sha256&&!/^[0-9a-f]{64}$/i.test(sha256)){$('directNotice').textContent=t('SHA-256 必須為 64 位十六進位字元。');return;}
  send('directDownload',{url,sha256,workers:Number($('directWorkers').value),chunk:Number($('directChunk').value),resume:$('directResume').checked,verify:$('directVerify').checked,proxy:directHasProxy&&$('directProxy').checked});
}
$('directStart').onclick=startDirect;
$('directCancel').onclick=()=>{if(nativeWindow==='url')requestCancel(true);};
for(const id of ['directUrl','directHash'])$(id).onkeydown=e=>{if(e.key==='Enter')startDirect();};
function updateManagement(){for(const side of ['local','remote']){const pane=$(side+'Pane'),allowed=!state.busy&&(side==='local'||state.connected&&state.protocol==='sftp');const selected=panes[side].entries.filter(e=>panes[side].selected.has(e.path)&&e.name!=='..');for(const b of pane.querySelectorAll('[data-manage]')){const op=b.dataset.manage;b.disabled=!allowed||(op==='rename'?selected.length!==1:op==='copy'? !selected.length||selected.some(e=>e.directory):['cut','delete'].includes(op)?!selected.length:false);}$(side+'ManageConfirm').disabled=!allowed;}}
function setupManagement(){for(const side of ['local','remote']){const pane=$(side+'Pane'),input=$(side+'ManageName'),confirm=$(side+'ManageConfirm');let pending='';const paths=()=>[...panes[side].selected];const submit=()=>{if(!pending||!input.value)return;send('manage',{op:pending,paths:pending==='mkdir'?[]:paths(),name:input.value});pending='';input.hidden=confirm.hidden=true;};confirm.onclick=submit;input.onkeydown=e=>{if(e.key==='Enter')submit();if(e.key==='Escape'){pending='';input.hidden=confirm.hidden=true;}};for(const b of pane.querySelectorAll('[data-manage]'))b.onclick=()=>{const op=b.dataset.manage;if(op==='rename'||op==='mkdir'){pending=op;input.value=op==='rename'?panes[side].entries.find(e=>panes[side].selected.has(e.path))?.name||'':'';input.hidden=confirm.hidden=false;input.focus();input.select();}else{pending='';input.hidden=confirm.hidden=true;send('manage',{op,paths:op==='paste'?[]:paths()});}};}}
function setupColumnResize(){for(const table of document.querySelectorAll('.file-scroll table,.worker-scroll table')){const headers=[...table.querySelectorAll('thead th')];headers.forEach((th,i)=>{const handle=document.createElement('span');handle.className='column-resizer';handle.setAttribute('role','separator');handle.setAttribute('aria-orientation','vertical');th.append(handle);handle.addEventListener('pointerdown',e=>{if(e.button!==0)return;e.preventDefault();e.stopPropagation();const widths=headers.map(h=>h.getBoundingClientRect().width);if(widths.some(w=>w===0))return;headers.forEach((h,j)=>h.style.width=widths[j]+'px');table.style.width=widths.reduce((a,b)=>a+b,0)+'px';table.style.minWidth='0';const start=e.clientX;handle.setPointerCapture(e.pointerId);handle.onpointermove=m=>{const w=Math.max(65,widths[i]+m.clientX-start);th.style.width=w+'px';table.style.width=(widths.reduce((a,b)=>a+b,0)-widths[i]+w)+'px';};handle.onlostpointercapture=()=>{handle.onpointermove=null;};});handle.onclick=e=>e.stopPropagation();});}}

function setupTransferDialogs(){$('remoteUpload').onclick=()=>{if(!state.busy&&state.connected)send('pickUpload');};}

function quickLookEntry(side){
  const p=panes[side];
  if(!p||p.selected.size!==1)return null;
  const e=p.entries.find(e=>p.selected.has(e.path));
  return e&&e.regular&&!e.directory&&e.name!=='..'?e:null;
}
function updateQuickLook(){
  for(const side of ['local','remote'])$(side+'Preview').disabled=state.busy||(side==='remote'&&!state.connected)||!quickLookEntry(side);
}
function requestQuickLook(side){
  if(state.busy||side!==nativeWindow||(side==='remote'&&!state.connected))return false;
  const entry=quickLookEntry(side);if(!entry)return false;
  send('preview',{path:entry.path});return true;
}
function handleQuickLookKey(e){
  if(nativeWindow==='preview'&&e.ctrlKey&&!e.altKey&&!e.metaKey&&['+','=','-','0'].includes(e.key)){
    e.preventDefault();changePreviewZoom(e.key==='0'?0:e.key==='-'?-1:1);return;
  }
  if(e.repeat||e.ctrlKey||e.altKey||e.metaKey||e.shiftKey)return;
  const space=e.code==='Space'||e.key===' ';
  if(nativeWindow==='preview'&&(space||e.key==='Escape')){
    e.preventDefault();send('closePreview');return;
  }
  if(!space||!['local','remote'].includes(nativeWindow))return;
  if(e.target?.closest?.('input,textarea,select,button,[contenteditable="true"]'))return;
  if(requestQuickLook(nativeWindow))e.preventDefault();
}
function setupQuickLook(){
  for(const side of ['local','remote'])$(side+'Preview').onclick=()=>requestQuickLook(side);
  $('previewClose').onclick=()=>send('closePreview');
  window.addEventListener('keydown',handleQuickLookKey,true);
  if(nativeWindow==='preview'){
    $('previewZoomOut').onclick=()=>changePreviewZoom(-1);
    $('previewZoomIn').onclick=()=>changePreviewZoom(1);
    $('previewZoomReset').onclick=()=>changePreviewZoom(0);
    const viewport=$('previewViewport');
    viewport.addEventListener('wheel',e=>{
      if(!e.ctrlKey)return;
      e.preventDefault();if(e.deltaY)changePreviewZoom(e.deltaY>0?-1:1);
    },{passive:false});
    new ResizeObserver(()=>applyPreviewZoom()).observe(viewport);
  }
}
function zoomLevels(kind){return kind==='text'?[50,75,100,125,150,200,250,300]:[25,50,75,100,125,150,200,300,400];}
function previewZoomSize(width,height,viewWidth,viewHeight,percent){
  if(![width,height,viewWidth,viewHeight].every(n=>Number.isFinite(n)&&n>0))return null;
  const scale=Math.min(viewWidth/width,viewHeight/height)*percent/100;
  const bounded=Math.min(scale,32768/Math.max(width,height));
  return {width:Math.max(1,Math.floor(width*bounded)),height:Math.max(1,Math.floor(height*bounded))};
}
function applyPreviewZoom(){
  const {kind,percent,width,height}=previewZoom,levels=zoomLevels(kind);
  $('previewZoomBar').hidden=!kind;
  $('previewZoomValue').textContent=percent+'%';
  $('previewZoomOut').disabled=!kind||percent===levels[0];
  $('previewZoomIn').disabled=!kind||percent===levels.at(-1);
  $('previewZoomReset').disabled=!kind||percent===100;
  if(kind==='text')$('previewText').style.fontSize=13*percent/100+'px';
  if(kind==='image'||kind==='video'){
    const viewport=$('previewViewport'),media=$(kind==='image'?'previewImage':'previewVideo');
    // Border-box dimensions exclude scrollbar feedback when the media overflows.
    const size=previewZoomSize(width,height,viewport.offsetWidth-2,viewport.offsetHeight-2,percent);
    if(size){media.style.width=size.width+'px';media.style.height=size.height+'px';}
  }
}
function setPreviewZoomKind(kind='',width=0,height=0){
  previewZoom={kind,percent:100,width,height};
  for(const id of ['previewImage','previewVideo']){$(id).style.width='';$(id).style.height='';}
  $('previewText').style.fontSize='';
  applyPreviewZoom();
  const viewport=$('previewViewport');viewport.scrollLeft=viewport.scrollTop=0;
}
function changePreviewZoom(direction){
  if(!previewZoom.kind)return;
  const levels=zoomLevels(previewZoom.kind),index=levels.indexOf(previewZoom.percent);
  previewZoom.percent=direction===0?100:levels[Math.max(0,Math.min(levels.length-1,index+direction))];
  applyPreviewZoom();
  if(previewZoom.percent===100){const viewport=$('previewViewport');viewport.scrollLeft=viewport.scrollTop=0;}
}
function resetPreviewMedia(player){
  player.onloadedmetadata=null;player.onerror=null;player.onresize=null;
  player.pause();const hadSource=player.getAttribute('src')!==null;player.removeAttribute('src');player.hidden=true;if(hadSource)player.load();
}
function renderPreview(data){
  const img=$('previewImage'), text=$('previewText'), status=$('previewStatus');
  const audio=$('previewAudio'),video=$('previewVideo');
  resetPreviewMedia(audio);resetPreviewMedia(video);
  img.onload=null;img.onerror=null;img.hidden=true;img.removeAttribute('src');
  setPreviewZoomKind();
  text.hidden=true;text.textContent='';text.scrollTop=0;text.scrollLeft=0;
  $('previewName').textContent=String(data.name||'');
  $('previewMeta').textContent=data.kind?fmt(data.bytes)+(data.kind==='image'?' · '+data.width+' × '+data.height:''):'';
  lastPreviewStatus=String(data.status||'');status.textContent=lastPreviewStatus?t(lastPreviewStatus):'';status.hidden=!lastPreviewStatus;
  if(data.kind==='text'){
    // Literal source only; no HTML injection, markdown rendering, linkification or script.
    text.textContent=String(data.text||'');text.hidden=false;setPreviewZoomKind('text');
  }else if(data.kind==='image'&&/^https:\/\/ms-sftp\.local\/preview-image\/[0-9a-f]{32}$/.test(data.image)){
    const url=data.image;
    img.onerror=()=>{if(img.getAttribute('src')!==url)return;img.hidden=true;setPreviewZoomKind();lastPreviewStatus='無法預覽此檔案的格式或內容。';status.textContent=t(lastPreviewStatus);status.hidden=false;};
    img.src=url;img.hidden=false;
    if(data.width>0&&data.height>0)setPreviewZoomKind('image',data.width,data.height);
    else img.onload=()=>{if(img.getAttribute('src')===url&&!img.hidden)setPreviewZoomKind('image',img.naturalWidth,img.naturalHeight);};
  }else if((data.kind==='audio'||data.kind==='video')&&/^https:\/\/ms-sftp\.local\/preview-media\/[0-9a-f]{32}$/.test(data.media)){
    const player=data.kind==='audio'?audio:video,url=data.media;
    const current=()=>player.getAttribute('src')===url;
    const fail=(key,reason)=>{
      if(!current())return;
      resetPreviewMedia(player);setPreviewZoomKind();lastPreviewStatus=key;status.textContent=t(key);status.hidden=false;
      if(nativeWindow==='preview')send('mediaRejected',{url,reason});
    };
    player.onerror=()=>fail('此影音格式或編碼無法播放。','decode');
    const checkVideo=()=>{
      if(!current()||player.currentSrc!==url||player.readyState<1)return false;
      if(data.kind!=='video')return true;
      const w=player.videoWidth,h=player.videoHeight;
      // Metadata and subsequent video resize events both pass this guard.
      // A renderer may already have allocated resources before the event.
      if(w>4096||h>4096||w*h>8847360){fail('影片尺寸超過快速預覽限制。','dimensions');return false;}
      if(w>0&&h>0){
        if(previewZoom.kind!=='video')setPreviewZoomKind('video',w,h);
        else{previewZoom.width=w;previewZoom.height=h;applyPreviewZoom();}
      }
      return true;
    };
    if(data.kind==='video')player.onresize=()=>{checkVideo();};
    player.onloadedmetadata=()=>{
      if(checkVideo()&&nativeWindow==='preview')send('mediaReady',{url});
    };
    // Explicit user play; never autoplay or launch an external player.
    player.src=url;player.hidden=false;
  }
}
