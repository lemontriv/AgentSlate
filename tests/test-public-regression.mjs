import assert from 'node:assert/strict';
import {basename, dirname, join} from 'node:path';
import {existsSync, readFileSync, utimesSync, writeFileSync} from 'node:fs';
import {cleanupIndex, scenario} from './fixture.mjs';

scenario('scoped queries combine explicit files and folders without widening saved reviews',({cli,put,reject})=>{
  for(const file of ['Docs/a.md','Docs/tmp/b.md','Code/a.cs','Other/a.md']) put(file,'sample');
  const files=cli('review','--path','Docs','--exclude-path','Docs/tmp','Code/a.cs','--save','focus').files;
  assert.deepEqual(files.map(f=>f.path).sort(),['Code/a.cs','Docs/a.md']);
  put('Docs/a.md','edited');
  put('Other/a.md','outside');
  assert.deepEqual(cli('status','--since-review','focus').files.map(f=>f.path),['Docs/a.md']);
  reject('diff','--since-review','focus','Other/a.md');
  reject('status','--path','Docs/../Other');
});

scenario('optimistic merge preserves separate edits and rejects conflicts and changed baselines',({put,read,prepare,apply,reject})=>{
  const file='notes.md';
  put(file,'a\nb\nc\n');
  const first=prepare(file), second=prepare(file), conflict=prepare(file);
  writeFileSync(first.prepared,'A\nb\nc\n');
  writeFileSync(second.prepared,'a\nb\nC\n');
  writeFileSync(conflict.prepared,'X\nb\nc\n');
  assert.equal(apply(file,first).changed,true);
  assert.equal(apply(file,second).merged,true);
  reject('optimistic','apply',file,'--from',conflict.prepared);
  const bad=prepare(file);
  writeFileSync(bad.baseline,'unrelated');
  reject('optimistic','apply',file,'--from',bad.prepared);
  assert.equal(read(file),'A\nb\nC\n');
  const retry=prepare(file);
  writeFileSync(retry.prepared,'X\nb\nC\n');
  assert.equal(apply(file,retry).changed,true);
});

scenario('one-time grants enforce ownership, expiry, revocation and single use under contention',async ({cli,run,attempt,put,env,peer,owner,reject,read,repo})=>{
  const file='approval.md', grant=['optimistic','allow','Lead',file];
  put(file,'baseline');
  cli('task','begin','Lead',file);
  const old=cli(...grant).key, revoked=cli(...grant).key;
  const check=['optimistic','check',file,'--copy','--key-stdin'];
  run(check,1,old);
  cli('optimistic','revoke','Lead',file);
  run(check,1,revoked);
  const expired=cli(...grant).key;
  // Age only this disposable project's grant without changing the system clock.
  const pending=join(repo,'pending.json');
  const state=JSON.parse(readFileSync(pending,'utf8'));
  state.atomicKeys[file].expires=new Date(0).toISOString();
  writeFileSync(pending,JSON.stringify(state));
  run(check,1,expired);
  const key=cli(...grant).key;
  env.SLATE_SESSION_ID=peer;
  reject(...grant);
  const {prepared,hash}=JSON.parse(run(check,0,key));
  writeFileSync(prepared,'approved');
  const apply=['optimistic','apply',file,'--expected-hash',hash,'--from',prepared,'--key-stdin'];
  const results=await Promise.all([attempt(apply,key),attempt(apply,key)]);
  assert.deepEqual(results.sort(),[0,1]);
  run(check,1,key);
  assert.equal(read(file),'approved');
  env.SLATE_SESSION_ID=owner;
  assert.equal(cli('task','find',file).tasks[0].name,'Lead');
});

scenario('board detects circular waits and enforces session ownership on replies',({cli,env,peer,owner,reject})=>{
  cli('task','begin','Author','article.md');
  env.SLATE_SESSION_ID=peer;
  cli('task','begin','Editor','review.md');
  const ask=cli('task','request','Editor','Author','article.md','Need text','--wait');
  const id=String(ask.id);
  reject('task','reply','Author',id,'done');
  env.SLATE_SESSION_ID=owner;
  const counter=cli('task','request','Author','Editor','review.md','Need review','--wait');
  assert.equal(cli('task','board').cycles.length,1);
  cli('task','reply','Author',id,'hold','checking');
  cli('task','reply','Author',id,'done');
  assert.equal(cli('task','board').cycles.length,0);
  const resolved=cli('task','inbox','Author').requests.find(r=>r.id===ask.id);
  assert.equal(resolved.note,'checking');
  assert.deepEqual(resolved.history.map(e=>e.status),['open','hold','done']);
  cli('task','cancel','Author',String(counter.id));
  assert.equal(cli('task','board').requests.filter(r=>r.waiting).length,0);
});

scenario('folder sharing and author edits retain separate pending changes after an external Git commit',({cli,put,read,env,peer,owner,commit})=>{
  const file='Docs/story.md',other='Docs/later.txt';
  put(file,'start\n'); put(other,'next\n');
  commit(file,other);
  cli('optimistic','default','Docs','allow-text');
  cli('task','begin','DocsTask',file,other);
  env.SLATE_SESSION_ID=peer;
  const copy=cli('edit','prepare',file);
  assert.equal(copy.owner,'DocsTask');
  writeFileSync(copy.prepared,'chapter\n');
  const result=cli('edit','apply',file,'--from',copy.prepared);
  assert.match(result.diff,/chapter/);
  env.SLATE_SESSION_ID=owner;
  put(other,'later\n');
  commit(file);
  assert.equal(read(file),'chapter\n');
  assert.deepEqual(cli('status').files.map(f=>f.path),[other]);
  assert.equal(cli('history').length,2);
});

scenario('text sharing checks formats before replacement and preserves valid edits',({cli,put,read,prepare,apply,reject,env,peer})=>{
  const cases=[
    ['config.json','{"a":1}','{"a":2,"a":3}','{"a":2,"A":3}'],
    ['config.ini','[A]\nX=1','[broken','[A]\nX=1\nX=2'],
    ['app.cs','class App {}','<<<<<<< HEAD\nclass App {}','class Main {}'],
    ['app.cpp','int a;','>>>>>>> branch','int b;']
  ];
  for(const [name,initial] of cases) put('Code/'+name,initial);
  put('Code/api.h','int a;');
  put('Code/item.uasset','asset');
  cli('optimistic','default','Code','allow-text');
  cli('task','begin','Build','--path','Code');
  env.SLATE_SESSION_ID=peer;
  for(const [name,initial,invalid,valid] of cases){
    const file='Code/'+name;
    const copy=prepare(file);
    writeFileSync(copy.prepared,invalid);
    reject('optimistic','apply',file,'--from',copy.prepared);
    assert.equal(read(file),initial);
    writeFileSync(copy.prepared,valid);
    assert.equal(apply(file,copy).changed,true);
    assert.equal(read(file),valid);
  }
  reject('optimistic','prepare','Code/api.h');
  reject('optimistic','prepare','Code/item.uasset');
});

scenario('cleanup observes the daily interval and preserves unsaved drafts and recovery files',({cli,put,prepare,scratch})=>{
  put('a.md','base');
  const clean=prepare('a.md'), dirty=prepare('a.md'), fresh=prepare('a.md'), altered=prepare('a.md');
  const index=cleanupIndex(scratch);
  const recovery=join(scratch,'.slate-recovery-example.bak');
  writeFileSync(recovery,'keep');
  writeFileSync(dirty.prepared,'unsaved');
  writeFileSync(altered.baseline,'modified baseline');
  const age=(file,days)=>{const date=new Date(Date.now()-days*86400000);utimesSync(file,date,date);};
  for(const draft of [clean,dirty,fresh,altered]){
    assert.equal(dirname(draft.prepared),scratch);
    for(const file of [draft.prepared,draft.baseline,join(index,basename(draft.prepared)+'.json')])
      age(file,draft===fresh?6:8);
  }
  age(recovery,8);
  cli('status');
  assert.ok(existsSync(clean.prepared));
  age(join(index,'last-scan'),2);
  cli('status');
  assert.ok(!existsSync(clean.prepared) && !existsSync(clean.baseline));
  assert.equal(readFileSync(dirty.prepared,'utf8'),'unsaved');
  for(const file of [dirty.baseline,fresh.prepared,fresh.baseline,altered.prepared,altered.baseline,recovery]) assert.ok(existsSync(file));
});

