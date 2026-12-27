import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFileSync,writeFileSync,readdirSync} from 'node:fs';
import {join} from 'node:path';
import {scenario} from './fixture.mjs';

const hash=text=>createHash('sha256').update(text).digest('hex').toUpperCase();

scenario('line merges respect insertions, repeated lines, BOM, CRLF and conflicting deletions',({cli,put,read,reject})=>{
  const file='lines.txt';
  // The fourth column is the merged text. Absent means the working copy must survive unchanged.
  const cases=[
    ['1\n2\n3','1\nB\n3','intro\n1\n2\n3','intro\n1\nB\n3'],
    ['1\n2\n3','A\n2\nC','1\nB\n3','A\nB\nC'],
    ['1\r\n2\r\n3','1\r\n3','A\r\n2\r\n3','A\r\n3'],
    ['1\n2','A\n2','A\n2','A\n2'],
    ['1\n2','1\nx\n2','1\ny\n2'],
    ['1\n2','1\nx\n2','1\nx\nB'],
    ['1\n2\n','1\nB\nx\n','1\n2\nx\n'],
    ['1\n2','2','X\n2'],
    ['1\n1\n2','1\n2','X\n1\n2'],
    ['1\0\n2','X\0\n2','1\0\nY'],
    ['1\n2','\uFEFF1\nB','A\n2']
  ];
  for(const [base,edit,current,expected] of cases){
    put(file,base);
    const copy=cli('optimistic','check',file,'--copy');
    assert.equal(hash(readFileSync(copy.baseline)),copy.hash);
    writeFileSync(copy.prepared,edit);
    put(file,current);
    const args=['optimistic','apply',file,'--from',copy.prepared,'--expected-hash',copy.hash];
    if(expected===undefined) reject(...args);
    else {
      const result=cli(...args);
      assert.ok(result.merged);
      assert.equal(result.changed,expected!==current);
      assert.equal(result.hash,hash(expected));
    }
    assert.equal(readFileSync(copy.prepared,'utf8'),edit);
    assert.equal(read(file),expected??current,JSON.stringify([base,edit,current]));
  }
});

scenario('parallel writers, no-op edits, released locks and ownership changes',async ({cli,put,read,path,parallelResult,reject,scratch,project})=>{
  const file='race.md';
  const check=()=>cli('optimistic','check',file,'--copy');
  const args=d=>['optimistic','apply',file,'--expected-hash',d.hash,'--from',d.prepared];
  put(file,'line\nmiddle\nlast');
  const left=check(),right=check();
  assert.equal(cli('task','find',file).total,0);
  writeFileSync(left.prepared,'first\nmiddle\nlast');
  writeFileSync(right.prepared,'line\nmiddle\nend');
  const merged=await Promise.all([parallelResult(args(left)),parallelResult(args(right))]);
  assert.deepEqual(merged.map(r=>r.status),[0,0]);
  assert.equal(merged.filter(r=>JSON.parse(r.output).merged).length,1);
  assert.equal(read(file),'first\nmiddle\nend');
  assert.equal(cli('task','find',file).total,0);
  const identical=check();
  assert.equal(cli(...args(identical)).changed,false);
  const writers=['alpha','beta'].map(name=>{
    const candidate=join(scratch,name+'.md');
    writeFileSync(candidate,name);
    return parallelResult(args({prepared:candidate,hash:identical.hash}));
  });
  const race=await Promise.all(writers);
  assert.deepEqual(race.map(r=>r.status).sort(),[0,1]);
  assert.equal(JSON.parse(race.find(r=>r.status===1).error).code,'conflict');
  assert.ok(['alpha','beta'].includes(read(file)));
  const prior=read(file), pending=check();
  writeFileSync(pending.prepared,'stale');
  cli('cl','claim','Editing','--create',file);
  reject('optimistic','check',file);
  reject(...args(pending));
  cli('cl','move','',file);
  cli('task','begin','Review',file);
  reject(...args(pending));
  reject('optimistic','check','RACE.md');
  reject('optimistic','check','../race.md');
  assert.equal(readFileSync(path(file),'utf8'),prior);
  assert.ok(!readdirSync(project).some(n=>n.startsWith('.slate-')));
});

scenario('batch preparation, review attribution and invalidation after an external Git commit',({commit,cli,run,put,read,env,peer,owner,reject,prepare,apply})=>{
  const file='Docs/guide.md',other='private.md',text='Docs/data.txt';
  put(file,'one\ntwo\nthree\n'); put(other,'local'); put(text,'untouched');
  commit(file,other,text);
  cli('optimistic','default','Docs','allow-optimistic');
  cli('task','begin','Guide',file,other,text);
  const batch=JSON.parse(run(['edit','prepare','--files',other,file,text],3));
  assert.equal(batch.failed,2);
  assert.ok(batch.files[0].error && batch.files[2].error);
  const copy=batch.files[1];
  assert.equal(copy.path,file);
  for(const p of [copy.prepared,copy.baseline]) assert.equal(readFileSync(p,'utf8'),read(file));
  reject('edit','prepare','--files',file,'--key-stdin');
  assert.ok(!prepare(file).diff);
  reject('edit','apply',other,'--from',copy.prepared);
  put(file,'one\nowner\nthree\n'); put(other,'draft');
  cli('task','finish','Guide',file,other,'--strict');
  env.SLATE_SESSION_ID=peer;
  const shared=prepare(file);
  assert.deepEqual([shared.owner,shared.assigned],['Guide','Guide']);
  assert.match(shared.diff,/owner/);
  writeFileSync(shared.prepared,'peer\nowner\nthree\n');
  assert.match(apply(file,shared).diff,/peer/);
  env.SLATE_SESSION_ID=owner;
  const update=last=>{
    const draft=cli('edit','prepare',file);
    writeFileSync(draft.prepared,'peer\nowner\n'+last+'\n');
    cli('edit','apply',file,'--from',draft.prepared);
  };
  update('stage');
  const brief=['review','brief','Guide',file];
  const review=run(brief);
  for(const label of ['optimistic=2','peer/shared','owner/shared']) assert.ok(review.includes(label),label);
  run([...brief,'--ack',review.match(/ack (\S+)$/)[1]]);
  update('final');
  const delta=run(brief);
  assert.match(delta,/owner\/shared/);
  assert.doesNotMatch(delta,/peer\/shared/);
  const stale=prepare(file);
  writeFileSync(stale.prepared,'obsolete');
  commit(file);
  reject('optimistic','apply',file,'--from',stale.prepared);
  assert.equal(read(file),'peer\nowner\nfinal\n');
  const check=cli('task','check','Guide',file);
  assert.ok(check.files[0].reasons.includes('git-head-changed'));
  cli('optimistic','policy','Guide',file,'exclusive');
  reject('optimistic','prepare',file);
});

scenario('typed folder policy, post-merge JSON validation and one-time retry',({cli,run,reject,put,read,prepare,apply,env,owner,peer})=>{
  const json='Lib/config.JSON',cpp='Lib/main.cpp';
  put(json,'{\n"a":1,\n"b":2\n}');
  put(cpp,'int x=1;\n\nint y=1;');
  const excluded=['Lib/Local/file.md','Lib/api.hpp','Lib/x.xyz','Lib/x.xlsx','Lib/x.umap'];
  for(const name of excluded) put(name,'original');
  for(const binary of ['file.xlsx','file.umap','file.uasset']){
    put(binary,'content');
    reject('edit','prepare',binary);
    reject('atomic','check',binary);
    reject('task','begin','Binary','--allow-atomic',binary);
  }
  cli('optimistic','default','Lib','allow-text');
  cli('optimistic','default','Lib/Local','exclusive');
  cli('task','begin','LibTask',json,cpp,...excluded);
  for(const name of excluded) reject('edit','prepare',name);
  reject('optimistic','policy','LibTask',excluded[2],'allow-atomic');
  cli('optimistic','policy','LibTask',excluded[1],'allow-atomic');
  put('external.cs','class A {}');
  cli('task','begin','Api','--allow-optimistic','external.cs');
  env.SLATE_SESSION_ID=peer;
  for(const name of [excluded[1],'external.cs']) assert.ok(prepare(name).prepared);
  const code=prepare(cpp);
  writeFileSync(code.prepared,'int x=9;\n\nint y=1;');
  put(cpp,'int x=1;\n\nint y=8;');
  assert.ok(apply(cpp,code).merged);
  assert.equal(read(cpp),'int x=9;\n\nint y=8;');
  const copy=prepare(json);
  const external='{\n"a":1,\n"c":2\n}';
  put(json,external);
  writeFileSync(copy.prepared,'{\n"c":3,\n"b":2\n}');
  reject('optimistic','apply',json,'--from',copy.prepared);
  assert.equal(read(json),external);
  writeFileSync(copy.prepared,'{\n"a":4,\n"b":2\n}');
  assert.ok(apply(json,copy).merged);
  assert.deepEqual(JSON.parse(read(json)),{a:4,c:2});
  const raw=cli('atomic','check',json,'--copy');
  for(const invalid of ['{"a":}', '[{"x":1,"\\u0078":2}]','{"n":{"x":1,"x":2}}']){
    writeFileSync(raw.prepared,invalid);
    reject('atomic','apply',json,'--from',raw.prepared,'--expected-hash',raw.hash);
    assert.deepEqual(JSON.parse(read(json)),{a:4,c:2});
  }
  env.SLATE_SESSION_ID=owner;
  cli('optimistic','policy','LibTask',json,'key-required');
  const {key}=cli('optimistic','allow','LibTask',json);
  env.SLATE_SESSION_ID=peer;
  const draft=JSON.parse(run(['edit','prepare',json,'--key-stdin'],0,key));
  const args=['edit','apply',json,'--from',draft.prepared,'--key-stdin'];
  writeFileSync(draft.prepared,'{');
  run(args,1,key);
  writeFileSync(draft.prepared,'{"ok":true}');
  run(args,0,key);
  assert.equal(JSON.parse(read(json)).ok,true);
  run(args,1,key);
});

scenario('assigned grants stay private and are invalidated by overlapping ownership and handoff',async ({commit,cli,run,parallelResult,reject,put,read,repo,env,peer,owner,project})=>{
  const file='shared.md',other='other.md';
  put(file,'start\nmiddle\nend');put(other,'extra');
  commit(file,other);
  cli('task','begin','Original',file,other);
  put(file,'start\nmiddle\nowner');
  cli('task','finish','Original',file,'--strict');
  const grant=['optimistic','allow','Original',file];
  const {key}=cli(...grant);
  assert.ok(!readFileSync(join(repo,'pending.json'),'utf8').includes(key));
  env.SLATE_SESSION_ID=peer;
  reject(...grant);
  reject('optimistic','revoke','Original',file);
  const check=f=>['optimistic','check',f,'--copy','--key-stdin'];
  run(check(other),1,key);
  const draft=JSON.parse(run(check(file),0,key));
  const args=['optimistic','apply',file,'--expected-hash',draft.hash,'--from',draft.prepared,'--key-stdin'];
  put(file,'ours\nmiddle\nowner');
  writeFileSync(draft.prepared,'theirs\nmiddle\nowner');
  run(args,1,key);
  writeFileSync(draft.prepared,'start\npeer\nowner');
  const attempts=await Promise.all([parallelResult(args,key),parallelResult(args,key)]);
  assert.deepEqual(attempts.map(r=>r.status).sort(),[0,1]);
  assert.ok(JSON.parse(attempts.find(r=>r.status===0).output).merged);
  run(args,1,key);
  run(check(file),1,key);
  const assignment=cli('task','find',file);
  assert.equal(assignment.total,1);
  assert.equal(assignment.tasks[0].assigned,1);
  assert.equal(read(file),'ours\npeer\nowner');
  env.SLATE_SESSION_ID=owner;
  const next=cli(...grant).key;
  env.SLATE_SESSION_ID=peer;
  const fresh=JSON.parse(run(check(file),0,next));
  const update=['edit','apply',file,'--from',fresh.prepared,'--key-stdin'];
  writeFileSync(fresh.prepared,'obsolete');
  cli('task','begin','Next',file);
  reject('optimistic','allow','Next',file);
  run(update,1,next);
  const handoff=['task','handoff','Next',file];
  const preview=cli(...handoff,'--dry-run');
  cli(...handoff,'--fingerprint',preview.fingerprint,'--accept-existing');
  run(update,1,next);
  assert.equal(read(file),'ours\npeer\nowner');
  assert.ok(!readdirSync(project).some(n=>n.startsWith('.slate-')));
});

