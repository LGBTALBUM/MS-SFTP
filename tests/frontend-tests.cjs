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
