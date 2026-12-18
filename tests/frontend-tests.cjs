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

assert.equal((html.match(/data-window="advanced"/g)||[]).length,1);
const advancedHtml=html.slice(html.indexOf('data-window="advanced"'),html.indexOf('data-window="local"'));
for(const id of ['secondaryHost','secondaryPort','proxyKind','proxyHost','proxyPort','proxyUser','proxyPassword','up','down','chunk','verify','adaptive','serverHash','resume','pack','advancedApply','advancedReset']){
 assert.equal((html.match(new RegExp('id="'+id+'"','g'))||[]).length,1,id);
 assert.ok(advancedHtml.includes('id="'+id+'"'),id+' in Advanced');
}
assert.match(html,/data-open="advanced"/);
const header=html.slice(html.indexOf('<header class="app-header">'),html.indexOf('</header>'));
assert.ok(header.includes('class="window-launchers"'));
assert.deepEqual([...header.matchAll(/data-open="([^"]+)"/g)].map(m=>m[1]),['local','remote','transfer','logs','advanced']);
console.log('PASS advanced settings placement and header launcher order');

// Execute the actual pure functions from app.js in isolation (not a browser/WebView test).
const extract=(start,end)=>src.slice(src.indexOf(start),src.indexOf(end));
const ctx=vm.createContext({Intl,Date,assert,strings:catalog['zh-TW'],collator:new Intl.Collator('zh-TW',{numeric:true,sensitivity:'base'})});
vm.runInContext(extract('function t(','function statusText(')+extract('function entryType(','function updateSortHeaders(')+extract('function visibleName(','function drawRows('),ctx);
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
