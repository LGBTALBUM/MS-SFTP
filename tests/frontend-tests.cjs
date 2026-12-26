'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),vm=require('node:vm');
const base=path.join(__dirname,'..','wwwroot');
const src=fs.readFileSync(path.join(base,'app.js'),'utf8');
const catalog=JSON.parse(fs.readFileSync(path.join(base,'i18n.json'),'utf8'));
const keys=Object.keys(catalog['zh-TW']).sort();
assert.deepEqual(Object.keys(catalog).sort(),['ca-ES','en-GB','ja-JP','zh-TW']);
const placeholders=s=>[...s.matchAll(/\{\d+(?::[^}]+)?\}/g)].map(m=>m[0]).sort();
for(const [locale,strings] of Object.entries(catalog)){
  assert.deepEqual(Object.keys(strings).sort(),keys,locale);
  for(const key of keys){assert.equal(typeof strings[key],'string');assert.ok(strings[key].length);assert.deepEqual(placeholders(strings[key]),placeholders(catalog['zh-TW'][key]),`${locale}: ${key}`);}
}
console.log(`PASS catalogue: ${keys.length} keys × 4 locales`);
const html=fs.readFileSync(path.join(base,'index.html'),'utf8');
const actions=['cut','copy','paste','rename','delete','mkdir'];
for(const action of actions){
 const matches=[...html.matchAll(new RegExp('<button[^>]*data-manage="'+action+'"[^>]*>[\\s\\S]*?</button>','g'))];
 assert.equal(matches.length,2,action+' toolbar count');
 for(const [button] of matches){
  assert.match(button,/aria-label="[^"]+"/);assert.match(button,/title="[^"]+"/);
  assert.match(button,/<svg aria-hidden="true"/);
 }
}
console.log('PASS accessible file toolbar icons');
const remoteToolbar=html.slice(html.indexOf('data-window="remote"'),html.indexOf('data-window="transfer"')).split('<div class="manage-editor">')[0];
for(const id of ['remoteUpload','download']){
 const matches=[...remoteToolbar.matchAll(new RegExp('<button[^>]*id="'+id+'"[^>]*>[\\s\\S]*?</button>','g'))];
 assert.equal(matches.length,1,id+' remote toolbar');
 assert.match(matches[0][0],/aria-label="[^"]+"/);
 assert.match(matches[0][0],/<svg aria-hidden="true"/);
}
assert.ok(src.includes("send('pickUpload')"));
assert.ok(src.includes("send('saveDownload'"));
console.log('PASS remote transfer dialog toolbar');
assert.match(html,/<button[^>]*id="downloadUrl"/);
assert.ok(src.includes("send('downloadUrl')"));
assert.ok(src.includes("$('downloadUrl').disabled=state.busy&&!state.directUrlActive"));
assert.equal((html.match(/data-window="url"/g)||[]).length,1);
for(const id of ['directUrl','directHash','directWorkers','directChunk','directResume','directVerify','directProxy','directStart','directCancel']){
 assert.equal((html.match(new RegExp('id="'+id+'"','g'))||[]).length,1,id);
 assert.ok(html.slice(html.indexOf('data-window="url"')).includes('id="'+id+'"'));
}
assert.ok(src.includes("send('directDownload'"));
assert.ok(src.includes("state.directUrlActive&&state.cancellable"));
console.log('PASS direct HTTP WebView window and busy guard');
assert.match(html,/<select id="themeMode"/);
const css=fs.readFileSync(path.join(base,'app.css'),'utf8');
assert.ok(css.includes(':root[data-theme="dark"]'));
assert.ok(css.includes('@media(forced-colors:active)'));
assert.ok(!css.includes('@media(prefers-color-scheme:dark)'));
assert.ok(src.includes("send('theme',{mode:"));
assert.ok(src.includes("case 'theme':applyTheme(data)"));
console.log('PASS host theme controls and explicit dark palette');

assert.equal((html.match(/data-window="advanced"/g)||[]).length,1);
const advancedHtml=html.slice(html.indexOf('data-window="advanced"'),html.indexOf('data-window="local"'));
for(const id of ['secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser','proxyPassword','up','down','chunk','verificationMode','adaptive','resume','pack','advancedApply','advancedReset']){
 assert.equal((html.match(new RegExp('id="'+id+'"','g'))||[]).length,1,id);
 assert.ok(advancedHtml.includes('id="'+id+'"'),id+' in Advanced');
}
assert.match(html,/data-open="advanced"/);
const header=html.slice(html.indexOf('<header class="app-header">'),html.indexOf('</header>'));
assert.ok(header.includes('class="window-launchers"'));
assert.deepEqual([...header.matchAll(/data-open="([^"]+)"/g)].map(m=>m[1]),['local','remote','transfer','logs','advanced']);
console.log('PASS advanced settings placement and header launcher order');
// Optional route fields must not veto independent transfer preferences.
const portNodes=Object.fromEntries(['advancedApply','advancedNotice','secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser','proxyPassword'].map(id=>[id,{value:'',textContent:'',valid:true,checkValidity(){return this.valid;}}]));
const portMessages=[];
const portCtx=vm.createContext({assert,$:id=>portNodes[id],state:{protocol:'sftp',connected:false},savedProxyPassword:false,options:()=>({verify:true,autoHash:true}),validOptions:()=>true,t:k=>k,send:(action,data)=>portMessages.push({action,...data}),messages:portMessages});
vm.runInContext(src.slice(src.indexOf("$('advancedApply').onclick=()=>{"),src.indexOf("$('advancedReset').onclick"))+`
$('proxyKind').value='direct';$('secondaryPort').valid=false;$('proxyPort').valid=false;
$('advancedApply').onclick();
assert.equal(messages.length,1);assert.equal(messages[0].secondaryHost,'');assert.equal(messages[0].secondaryPort,22);assert.equal(messages[0].proxyPort,1080);
$('secondaryHost').value='   ';$('advancedApply').onclick();assert.equal(messages.length,2);
$('secondaryHost').value='secondary.invalid';$('advancedApply').onclick();assert.equal(messages.length,2);
$('secondaryPort').valid=true;$('advancedApply').onclick();assert.equal(messages[2].secondaryPort,22);
$('secondaryPort').value='2022';$('advancedApply').onclick();assert.equal(messages[3].secondaryPort,2022);
$('proxyKind').value='socks5';$('proxyHost').value='proxy.invalid';$('advancedApply').onclick();assert.equal(messages.length,4);
$('proxyPort').valid=true;$('proxyPort').value='1080';$('advancedApply').onclick();assert.equal(messages.length,5);
state.protocol='smb';$('secondaryPort').valid=false;$('proxyPort').valid=false;$('advancedApply').onclick();assert.equal(messages.length,6);
state.protocol='sftp';state.connected=true;$('advancedApply').onclick();assert.equal(messages.length,7);
`,portCtx);
console.log('PASS optional secondary SFTP and inactive proxy port saving');

const strategyCtx=vm.createContext({assert});
vm.runInContext(src.slice(src.indexOf('function verificationMode('),src.indexOf('function applyOptions('))+`
for(const mode of ['off','readback','server','auto'])assert.equal(verificationMode(verificationFlags(mode)),mode);
assert.equal(verificationMode({verify:true,serverHash:true}),'server');
assert.equal(verificationMode({verify:false,serverHash:true}),'off');
`,strategyCtx);
const verifyNodes=Object.fromEntries(['verificationProgress','verificationBar','verificationLabel','verificationPercent'].map(id=>[id,{removeAttribute(k){delete this[k];}}]));
const verifyCtx=vm.createContext({assert,$:id=>verifyNodes[id],t:(k,...args)=>k.replace(/\{(\d+)\}/g,(_,i)=>args[i])});
vm.runInContext(src.slice(src.indexOf('function renderVerification('),src.indexOf('function renderStats('))+`
renderVerification({kind:'local',done:5,total:10});assert.equal($('verificationBar').value,50);assert.equal($('verificationProgress').hidden,false);
renderVerification({kind:'server',done:0,total:10});assert.equal($('verificationBar').value,undefined);
renderVerification({kind:'readback',done:12,total:10});assert.equal($('verificationBar').value,100);
renderVerification({kind:'batch',done:2,total:4});assert.equal($('verificationPercent').textContent,'2 / 4 個 Worker');
renderVerification(null);assert.equal($('verificationProgress').hidden,true);
`,verifyCtx);
console.log('PASS verification strategy migration and independent progress states');

assert.equal((html.match(/id="savedProfile"/g)||[]).length,1);
assert.match(html,/<button id="forget"[^>]*>刪除所選連線/);
assert.ok(src.includes("profileId:$('savedProfile').value"));
assert.ok(src.includes("case 'profiles':if(nativeWindow==='connection')renderProfiles(data)"));
assert.ok(!src.includes("option.innerHTML"));
const profileNodes={savedProfile:{value:'',replaceChildren(...children){this.children=children;}}};
const profileCtx=vm.createContext({assert,profileItems:[],t:k=>k,update:()=>{},document:{createElement:()=>({})},$:id=>profileNodes[id]});
vm.runInContext(src.slice(src.indexOf('function renderProfiles('),src.indexOf('function resetProfile(')),profileCtx);
vm.runInContext(`
renderProfiles({selectedId:'id2',items:[{id:'id1',protocol:'sftp',host:'one.invalid',port:2022,user:'alice',root:''},{id:'id2',protocol:'sftp',host:'2001:db8::1',port:2023,user:'<img>',root:''}]});
assert.equal($('savedProfile').children.length,3);
assert.equal($('savedProfile').children[2].textContent,'SFTP · <img>@[2001:db8::1]:2023');
assert.equal($('savedProfile').value,'id2');
renderProfiles({selectedId:'',items:[{id:'id1',protocol:'sftp',host:'one.invalid',port:2022,user:'alice',root:''}]});
assert.equal($('savedProfile').children.length,2);
assert.equal($('savedProfile').value,'');
`,profileCtx);
console.log('PASS saved profile list, host/port labels and literal rendering');


// Execute the actual pure functions from app.js in isolation (not a browser/WebView test).
const extract=(start,end)=>src.slice(src.indexOf(start),src.indexOf(end));
const ctx=vm.createContext({Intl,Date,assert,strings:catalog['zh-TW'],collator:new Intl.Collator('zh-TW',{numeric:true,sensitivity:'base'})});
vm.runInContext(extract('function t(','function statusText(')+extract('function entryType(','function updateSortHeaders(')+extract('function visibleName(','function drawRows(')+extract('function replacePaneEntries(','function renderPane('),ctx);
vm.runInContext(`
const rows=[{name:'file10.txt',path:'/10',size:10,modified:'2026-01-02T00:00:00Z',regular:true},{name:'file2.txt',path:'/2',size:2,modified:'2026-01-01T00:00:00Z',regular:true},{name:'..',path:'/',directory:true,size:0},{name:'unknown',path:'/u',size:-1,regular:true}];
assert.equal(sortedEntries(rows,'name',false)[1].name,'file2.txt');
assert.equal(sortedEntries(rows,'size',true)[1].size,10);
assert.equal(sortedEntries(rows,'modified',false)[1].name,'file2.txt');
assert.equal(sortedEntries(rows,'modified',true)[1].name,'file10.txt');
assert.equal(sortedEntries(rows,'modified',false).at(-1).name,'unknown');
assert.equal(formatModified(rows[3]),'—');
assert.equal(visibleName('a\\u202eb\\u200bc'),'a[U+202E]b[U+200B]c');
assert.equal(visibleName('繁體中文 日本語 Català'),'繁體中文 日本語 Català');
assert.equal(rows[0].name,'file10.txt');
`,ctx);
console.log('PASS sorting, missing metadata, Unicode display');
// Deterministic generated filenames and ordering invariants.
vm.runInContext(`
let seed=9471; const rnd=()=>{seed=(Math.imul(1664525,seed)+1013904223)>>>0;return seed;};
for(let i=0;i<2000;i++){
 const n=rnd()%100000;const a=[{name:'f'+n,path:'/a',size:n},{name:'f'+(n+1),path:'/b',size:n+1},{name:'..',path:'/',directory:true},{name:'unknown',path:'/u',size:-1}];
 assert.equal(sortedEntries(a,'size',true)[1].size,n+1);assert.equal(sortedEntries(a,'size',false)[1].size,n);
 const controls=['\\u202e','\\u200b','\\u2066','\\u2028']; const c=controls[rnd()%controls.length];assert.ok(visibleName('file'+c+'.txt').includes('[U+'));assert.ok(!visibleName(c).includes(c));
}
`,ctx);
console.log('PASS 2,000 generated frontend cases');

vm.runInContext(`
let state={connected:true,protocol:'sftp'};
assert.equal(transferable({name:'folder',directory:true,regular:false}),true);
assert.equal(transferable({name:'..',directory:true,regular:true}),false);
assert.equal(transferable({name:'file',directory:false,regular:true}),true);
assert.equal(transferable({name:'link',directory:false,regular:false}),false);
for(const protocol of ['smb','ftp','ftps','http','https']){state.protocol=protocol;assert.equal(transferable({name:'folder',directory:true}),true);}
state.protocol='sftp';state.connected=false;assert.equal(transferable({name:'folder',directory:true}),false);
`,ctx);
console.log('PASS folder selection policy');
vm.runInContext(`
state.busy=true;state.connected=true;
const p={entries:[],selected:new Set(),anchor:null,sort:'name',descending:false};
replacePaneEntries(p,'/',rows);
selectPaneEntry(p,1,{});assert.deepEqual([...p.selected],['/2']);
selectPaneEntry(p,2,{ctrlKey:true});assert.deepEqual([...p.selected],['/2','/10']);
selectPaneEntry(p,3,{shiftKey:true});assert.deepEqual([...p.selected],['/10','/u']);
replacePaneEntries(p,'/',rows.filter(e=>e.path!=='/10'));assert.deepEqual([...p.selected],['/u']);assert.equal(p.anchor,null);
replacePaneEntries(p,'/other',rows);assert.equal(p.selected.size,0);
state.busy=false;
`,ctx);
assert.match(src,/row.addEventListener\('click',ev=>\{row.focus.*selectPaneEntry/);
assert.match(src,/row.addEventListener\('dragstart',ev=>\{if\(state.busy/);
assert.match(src,/row.addEventListener\('dblclick',\(\)=>\{if\(!state.busy/);
console.log('PASS selection during busy state, refresh retention, drag/navigation safeguards');


// Run theme and URL bridge handlers from the actual embedded JS with a tiny
// deterministic DOM substitute; this does not emulate Windows/WebView2.
const uiNodes={};
const makeNode=()=>({value:'',checked:false,disabled:false,textContent:'',checkValidity:()=>true});
const uiCtx=vm.createContext({assert,document:{documentElement:{dataset:{}}},nativeWindow:'url',state:{busy:false,directUrlActive:false,cancellable:false},directHasProxy:true,t:k=>k,$:id=>uiNodes[id]??=(makeNode()),send:(action,args)=>messages.push({action,...args})});
const messages=[];
vm.runInContext(extract('function applyTheme(',"$('themeMode').onchange=")+extract('function updateDirect(){',"$('directStart').onclick="),uiCtx);
vm.runInContext(`
applyTheme({mode:'dark',dark:true,highContrast:false});
assert.equal(document.documentElement.dataset.theme,'dark');assert.equal($('themeMode').value,'dark');
applyTheme({mode:'light',dark:false,highContrast:false});
assert.equal(document.documentElement.dataset.theme,'light');
applyTheme({mode:'system',dark:true,highContrast:true});
assert.equal(document.documentElement.dataset.theme,'contrast');
applyTheme({mode:'invalid',dark:false,highContrast:false});
assert.equal(document.documentElement.dataset.theme,'contrast');
$('directUrl').value='https://example.org/file.zip';
$('directWorkers').value='12';$('directChunk').value='16';
$('directProxy').checked=true;startDirect();
state.busy=true;state.directUrlActive=true;state.cancellable=true;updateDirect();startDirect();
assert.equal($('directStart').disabled,true);assert.equal($('directCancel').disabled,false);
state.directUrlActive=false;updateDirect();assert.equal($('directCancel').disabled,true);
`,uiCtx);
assert.equal(messages.length,1);
assert.equal(messages[0].action,'directDownload');
assert.equal(messages[0].workers,12);
assert.equal(messages[0].proxy,true);
console.log('PASS theme and direct URL bridge behaviour');

// Quick Look: verify keyboard routing, exact selection, literal text, image URL gate, and clearing.
assert.equal((html.match(/data-window="preview"/g)||[]).length,1);
for(const side of ['local','remote']){
 assert.match(html,new RegExp('id="'+side+'Preview"[^>]*aria-label="快速預覽 \\(Space\\)"'));
}
assert.match(html,/<pre id="previewText"[^>]*hidden/);
assert.ok(src.includes("case 'preview':if(nativeWindow==='preview')renderPreview(data)"));
const previewMessages=[];
const previewCtx=vm.createContext({assert,messages:previewMessages,Map,Set});
vm.runInContext(`
const elements=new Map();
const $=id=>{if(!elements.has(id))elements.set(id,{hidden:true,textContent:'',style:{},offsetWidth:802,offsetHeight:602,disabled:false,removeAttribute(k){delete this[k];},getAttribute(k){return this[k]??null;},pause(){this.paused=true;},load(){this.loads=(this.loads||0)+1;}});return elements.get(id);};
const panes={local:{entries:[{name:'x.txt',path:'C:/x.txt',regular:true,directory:false}],selected:new Set(['C:/x.txt'])},remote:{entries:[],selected:new Set()}};
const state={busy:false,connected:false};
let nativeWindow='local',lastPreviewStatus='',previewZoom={kind:'',percent:100,width:0,height:0};
const t=x=>x,fmt=x=>String(x);
const send=(action,data={})=>messages.push({action,...data});
`+src.slice(src.indexOf('function quickLookEntry('))+`
const key=(target=null,extra={})=>({code:'Space',key:' ',target,preventDefault(){this.prevented=true;},...extra});
let e=key();handleQuickLookKey(e);assert.ok(e.prevented);assert.equal(messages.length,1);assert.equal(messages[0].path,'C:/x.txt');
handleQuickLookKey(key({closest:()=>true}));handleQuickLookKey(key(null,{repeat:true}));
panes.local.selected.add('C:/other.txt');handleQuickLookKey(key());assert.equal(messages.length,1);
panes.local.selected=new Set(['C:/x.txt']);state.busy=true;handleQuickLookKey(key());assert.equal(messages.length,1);
state.busy=false;panes.local.entries[0].directory=true;handleQuickLookKey(key());assert.equal(messages.length,1);
nativeWindow='preview';handleQuickLookKey(key());assert.equal(messages[1].action,'closePreview');
handleQuickLookKey({key:'Escape',preventDefault(){}});assert.equal(messages[2].action,'closePreview');
renderPreview({kind:'text',name:'<img>',text:'<script>alert(1)</script>',bytes:24});
assert.equal($('previewText').textContent,'<script>alert(1)</script>');assert.equal($('previewName').textContent,'<img>');assert.equal($('previewText').hidden,false);
assert.equal($('previewZoomBar').hidden,false);changePreviewZoom(1);assert.equal($('previewText').style.fontSize,'16.25px');
let zoomKey=key(null,{ctrlKey:true,key:'0'});handleQuickLookKey(zoomKey);assert.equal(zoomKey.prevented,true);assert.equal($('previewText').style.fontSize,'13px');
renderPreview({kind:'image',image:'https://attacker.invalid/x',bytes:1});assert.equal($('previewImage').hidden,true);assert.equal($('previewImage').src,undefined);assert.equal($('previewText').textContent,'');
const token='a'.repeat(32);renderPreview({kind:'image',image:'https://ms-sftp.local/preview-image/'+token,bytes:1,width:1600,height:900});
assert.equal($('previewImage').hidden,false);assert.ok($('previewImage').src.endsWith(token));
assert.equal($('previewImage').style.width,'800px');assert.equal($('previewImage').style.height,'450px');
changePreviewZoom(1);changePreviewZoom(1);assert.equal($('previewImage').style.width,'1200px');assert.equal($('previewImage').style.height,'675px');
for(let i=0;i<20;i++)changePreviewZoom(1);
assert.equal($('previewZoomValue').textContent,'400%');assert.equal($('previewZoomIn').disabled,true);
changePreviewZoom(0);assert.equal($('previewImage').style.width,'800px');
$('previewViewport').offsetWidth=402;applyPreviewZoom();assert.equal($('previewImage').style.width,'400px');$('previewViewport').offsetWidth=802;
renderPreview({kind:'',status:''});assert.equal($('previewImage').src,undefined);assert.equal($('previewText').hidden,true);
const media='https://ms-sftp.local/preview-media/'+token;
renderPreview({kind:'audio',name:'sample.mp3',media,bytes:10});
const audio=$('previewAudio'),video=$('previewVideo');
assert.equal(audio.src,media);assert.equal(audio.hidden,false);assert.equal(video.hidden,true);assert.equal($('previewZoomBar').hidden,true);
audio.currentSrc=media;audio.readyState=1;audio.onloadedmetadata();
assert.equal(messages.at(-1).action,'mediaReady');assert.equal(messages.at(-1).url,media);
const oldReady=audio.onloadedmetadata;
renderPreview({kind:'video',media:'https://evil.invalid/video.mp4'});
assert.equal(audio.src,undefined);assert.equal(audio.paused,true);assert.equal(video.hidden,true);
const before=messages.length;oldReady();assert.equal(messages.length,before);
renderPreview({kind:'video',media,bytes:20});assert.equal(video.src,media);assert.equal(video.hidden,false);
video.currentSrc=media;video.readyState=1;video.videoWidth=8192;video.videoHeight=2160;
video.onloadedmetadata();assert.equal(video.hidden,true);assert.equal(video.src,undefined);
assert.equal($('previewStatus').textContent,'影片尺寸超過快速預覽限制。');
renderPreview({kind:'video',media,bytes:20});video.currentSrc=media;video.readyState=1;video.videoWidth=1920;video.videoHeight=1080;video.onloadedmetadata();
assert.equal(messages.at(-1).action,'mediaReady');
const loads=video.loads;changePreviewZoom(1);assert.equal(video.src,media);assert.equal(video.loads,loads);assert.equal(video.style.width,'1000px');
video.videoWidth=1280;video.videoHeight=720;video.onresize();assert.equal($('previewZoomValue').textContent,'125%');
video.videoWidth=7680;video.videoHeight=4320;const staleResize=video.onresize;video.onresize();assert.equal(video.hidden,true);assert.equal(video.src,undefined);
assert.equal(messages.at(-1).action,'mediaRejected');assert.equal(messages.at(-1).reason,'dimensions');assert.equal(video.onresize,null);
const rejected=messages.length;staleResize();assert.equal(messages.length,rejected);
renderPreview({kind:'video',media:'https://ms-sftp.local/preview-media/'+'b'.repeat(32),bytes:20});staleResize();assert.equal(video.hidden,false);assert.equal(messages.length,rejected);
video.onerror();assert.equal($('previewZoomBar').hidden,true);assert.equal(video.hidden,true);assert.equal($('previewStatus').textContent,'此影音格式或編碼無法播放。');
renderPreview({kind:'audio',media,bytes:20});renderPreview({kind:'',status:''});
assert.equal(audio.hidden,true);assert.equal(audio.src,undefined);assert.equal(video.src,undefined);

`,previewCtx);
console.log('PASS Quick Look selection, shortcuts, literal rendering, token URL guard and content zoom');
assert.match(html,/media-src 'self'/);
assert.match(html,/<audio[^>]*id="previewAudio"[^>]*controls/);
assert.match(html,/<video[^>]*id="previewVideo"[^>]*controls/);
console.log('PASS media lifecycle, URL gate, metadata guard, decoder error and clearing');

// Transfer view switching is presentation-only; all modes share live rows.
const modeNames=['table','grid','lines','simple'];
assert.deepEqual([...html.matchAll(/data-transfer-view="([^"]+)"/g)].map(m=>m[1]),modeNames);
assert.match(html,/data-transfer-view="table"[^>]*aria-pressed="true"/);
assert.match(html,/id="workerView" data-view="table"/);
const viewButtons=modeNames.map(mode=>({dataset:{transferView:mode},setAttribute(k,v){this[k]=v;}}));
const workerBody={rows:[],deleteRow(i){this.rows.splice(i,1);},insertRow(){const r={cells:[],insertCell(){this.cells.push({dataset:{},style:{setProperty(k,v){this[k]=v;}}});}};this.rows.push(r);return r;}};
const workerView={dataset:{view:'table'},hidden:false};
const viewCtx=vm.createContext({assert,document:{querySelectorAll:()=>viewButtons},$:id=>id==='workers'?workerBody:workerView,buttons:viewButtons,body:workerBody,view:workerView,t:k=>k,statusText:k=>k});
vm.runInContext(extract('function setTransferView(','function renderStats(')+`
setupTransferViews();
renderWorkerRows([{id:1,speed:8,bytes:1048576,status:'active'},{id:2,speed:4,bytes:0,status:'waiting'}]);
assert.equal(body.rows[0].cells[1].style['--worker-rate'],'100%');
assert.equal(body.rows[1].cells[1].style['--worker-rate'],'50%');
for(const button of buttons){
 button.onclick();assert.equal(view.dataset.view,button.dataset.transferView);
 assert.equal(view.hidden,button.dataset.transferView==='simple');
 assert.equal(buttons.filter(b=>b['aria-pressed']==='true').length,1);
 assert.equal(body.rows.length,2);
}
renderWorkerRows([{id:1,speed:0,bytes:2097152,status:'waiting'}]);
assert.equal(body.rows.length,1);assert.equal(body.rows[0].cells[2].textContent,'2.00');
assert.equal(body.rows[0].cells[1].style['--worker-rate'],'0%');
buttons[0].onclick();assert.equal(view.hidden,false);assert.equal(body.rows[0].cells[2].textContent,'2.00');
setTransferView('invalid');assert.equal(view.dataset.view,'table');
`,viewCtx);
console.log('PASS four mutually exclusive transfer views, live worker updates and stale-row removal');
const controlNodes=new Map(['resetConnections','skipVerification','speed','progress','percent'].map(id=>[id,{disabled:true,textContent:''}]));
const controlMessages=[];
const controlCtx=vm.createContext({assert,$:id=>controlNodes.get(id),send:(action,data)=>controlMessages.push({action,...data}),messages:controlMessages,t:k=>k,statusText:k=>k,renderTraffic:()=>{},renderWorkerRows:()=>{},renderVerification:()=>{},renderPaths:()=>{}});
vm.runInContext('let lastStats=null;'+extract('let skipArmed=null;','function setTransferView(')+extract('function renderStats(','bridge?.addEventListener')+`
const packet=(controlId,canReset,canSkip)=>({controlId,canReset,canSkip,speed:0,percent:100,phase:'Validating',workers:[]});
renderStats(packet('one',true,false));$('resetConnections').onclick();
assert.equal(messages[0].controlId,'one');assert.equal($('resetConnections').disabled,true);
renderStats(packet('one',false,true));$('skipVerification').onclick();
assert.equal(messages.length,1);
renderStats(packet('two',false,true));$('skipVerification').onclick();
assert.equal(messages.length,1);$('skipVerification').onclick();
assert.equal(messages[1].controlId,'two');assert.equal(messages[1].action,'skipVerification');
clearTransferControls();$('skipVerification').onclick();assert.equal(messages.length,2);
renderStats(packet(null,true,true));assert.equal($('resetConnections').disabled,true);assert.equal($('skipVerification').disabled,true);
`,controlCtx);
console.log('PASS transfer control identity, confirmation reset and unavailable control guards');

const cancelCtx=vm.createContext({assert,messages:[]});
vm.runInContext(`let state={cancellable:false};const send=(action,data)=>messages.push({action,...data});`+extract('function requestCancel(','function updateDirect(')+`
requestCancel(false);assert.equal(messages.length,0);
state={cancellable:true,cancelId:'first',directUrlActive:false};requestCancel(true);assert.equal(messages.length,0);
requestCancel(false);assert.equal(messages[0].cancelId,'first');
state={cancellable:true,cancelId:'next',directUrlActive:true};requestCancel(true);assert.equal(messages[1].cancelId,'next');
state={cancellable:true,cancelId:null};requestCancel(false);assert.equal(messages.length,2);
`,cancelCtx);
console.log('PASS Cancel operation identity and direct URL guard');

const routeNode={hidden:true,textContent:''};
const routeCtx=vm.createContext({assert,$:()=>routeNode,t:(k,...v)=>k.replace(/\{(\d+)\}/g,(_,i)=>v[i]),node:routeNode});
vm.runInContext(extract('function renderPaths(','function renderStats(')+`
renderPaths([{id:1,active:5,speed:42.5},{id:2,active:2,speed:10}]);
assert.equal(node.hidden,false);assert.ok(node.textContent.includes('42.50'));assert.ok(node.textContent.includes('P2'));
renderPaths(null);assert.equal(node.hidden,true);assert.equal(node.textContent,'');
`,routeCtx);
assert.ok(html.includes('id="pathStats" hidden'));
console.log('PASS endpoint telemetry and clearing between jobs');

const netNodes=Object.fromEntries(['networkDiscover','networkProbe','networkSummary','networkResults'].map(k=>[k,{hidden:false,textContent:'',disabled:false}]));
const netCtx=vm.createContext({assert,$:id=>netNodes[id],state:{busy:false,networkProbeAvailable:false},nativeWindow:'advanced',lastNetworkDiagnostics:null,messages:[],send:(...x)=>{} ,t:(k,...args)=>k.replace(/\{(\d+)\}/g,(_,i)=>args[i])});
vm.runInContext(extract('function updateNetworkButtons(','function renderPaths(')+`
updateNetworkButtons();assert.equal($('networkDiscover').disabled,false);assert.equal($('networkProbe').disabled,true);
state.networkProbeAvailable=true;updateNetworkButtons();assert.equal($('networkProbe').disabled,false);
const a={candidate:true,family:6,prefixGroup:'2001:db8::/64',interfaceName:'<img src=x>',interfaceIndex:24,interfaceUp:true,ip:'2001:db8::2',prefixLength:128,kind:'ipv6-global',state:'Preferred',origin:'RouterAdvertisement',gateways:[]};
renderNetworkDiagnostics({inventory:{addresses:[a],unreadableInterfaces:0},report:{defaultRoutes:[{localAddress:'2001:db8::4',target:'P1',destination:'2001:db8::3',port:2022,status:'Connected',milliseconds:31}],results:[{source:a.ip,localAddress:a.ip,target:'P1',destination:'2001:db8::3',port:2022,status:'Connected',milliseconds:32}],unresolved:[]}});
assert.ok($('networkResults').textContent.includes('<img src=x>'));assert.ok($('networkResults').textContent.includes('32.0 ms'));assert.ok($('networkResults').textContent.includes('不同本機來源位址'));assert.ok($('networkResults').textContent.includes('Windows 自動選址'));
renderNetworkDiagnostics({error:'cancelled'});assert.equal($('networkResults').hidden,true);assert.equal($('networkResults').textContent,'');
`,netCtx);
assert.match(html,/<details[^>]*id="networkPanel"/);assert.ok(!html.includes('id="networkAdapterStart"'));assert.ok(!src.includes("send('networkAdapterStart'") );
assert.ok(!html.includes('id="networkAdapterCleanup"'));assert.ok(!src.includes("send('networkAdapterCleanup'") );
console.log('PASS read-only network diagnostics controls and literal rendering');

assert.match(html,/<option value="mtsg">MTSG \(QUIC \/ HTTP\/3\)<\/option>/);
assert.match(html,/<span id="userLabel">Username<\/span>/);
assert.ok(src.includes("TLS SHA-256 Fingerprint")&&src.includes("Data Token"));
assert.ok(src.includes("state.protocol!=='mtsg'"));
console.log("PASS MTSG QUIC protocol selector and credential fields");
