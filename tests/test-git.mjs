import {scenario} from './fixture.mjs';
import assert from 'node:assert/strict';
import {existsSync,readFileSync,writeFileSync,readdirSync,unlinkSync,mkdirSync,renameSync} from 'node:fs';
import {join,dirname} from 'node:path';
import {spawnSync} from 'node:child_process';

scenario('requires an existing worktree root and isolates legacy state',({cli,put,reject,project,client,repo,git})=>{
  const raw=join(dirname(project),'no Git');
  mkdirSync(raw);
  reject('register',raw);
  assert.ok(!existsSync(join(raw,'.git')));
  put('nested/empty','no');
  reject('register',join(project,'nested'));
  const old=join(client,'data','recent.json');
  writeFileSync(old,'["legacy"]');
  assert.equal(cli('register',project).head,'unborn');
  assert.equal(readFileSync(old,'utf8'),'["legacy"]');
  assert.equal(cli('status').branch,'main');
  assert.ok(!existsSync(join(client,'usage')));
  assert.deepEqual(cli('history'),[]);
  assert.equal(cli('status').head,'unborn');
  for(const verb of ['submit','restore','export','edit-message','backup','verify','repair','shelf','revert','undo','discard','gc','reflog']){
    reject(verb);
  }
  assert.equal(git('status','--porcelain'),'?? nested/');
  for(const path of ['revisions','objects','shelves','backups'])assert.ok(!existsSync(join(repo,path)));
});

scenario('--path accepts allowed dotfiles while preserving directory and protected path rules',({cli,put,commit,path,reject})=>{
  const files=['.gitignore','src/.gitignore','.gitattributes','.editorconfig','.slateignore'];
  for(const file of files) put(file,'# initial\n');
  commit(...files);
  for(const file of files) {
    put(file,'# edited\n');
    assert.deepEqual(cli('status','--path',file).files,cli('status',file).files);
  }
  assert.deepEqual(cli('review','--path','.gitignore','--save','rules').paths,['.gitignore']);
  unlinkSync(path('.gitignore'));
  assert.equal(cli('status','--path','.gitignore').files[0].item,'deleted');
  assert.deepEqual(cli('status','--since','rules').paths,['.gitignore']);
  put('.github/workflows/test.yml','# test\n');
  assert.deepEqual(cli('status','--path','.github').paths,['.github/workflows/test.yml']);
  for(const target of ['.git','.git/config','.env','bin','src/.slateignore','.gitignore/private']){
    reject('status','--path',target);
  }
});

scenario('status, history and reviews are read-only, path-safe and respect both ignore files',({git,cli,commit,put,path,reject,run,repo,client})=>{
  const file='src/한 글 [1].txt';
  put(file,'original\n');
  put('tracked.txt','before\n');
  put('gone.txt','gone');
  put('move.txt','rename');
  const head=commit(file,'tracked.txt','gone.txt','move.txt');
  put('.gitignore','*.private\ntracked.txt\n');
  put('.slateignore','ignore-me.txt\n');
  put('hide.private','not for Slate'); put('ignore-me.txt','private');
  put('tracked.txt','tracked'); put('credentials.txt','no');
  put(file,'only in index\n'); git('add','--',file);
  put(file,'SAMPLE_DIRTY_TEXT_5372\n');
  unlinkSync(path('gone.txt')); renameSync(path('move.txt'),path('moved.txt'));
  put('-dash.md','hello'); put('src/peer.md','test');
  const before=readFileSync(path('.git/index'));
  const status=cli('status');
  assert.equal(status.head,head);
  assert.equal(status.files.find(f=>f.path===file).code,'MM');
  assert.equal(status.files.find(f=>f.path==='gone.txt').item,'deleted');
  for(const hidden of ['hide.private','ignore-me.txt','credentials.txt']) {
    assert.ok(!status.paths.includes(hidden));
    reject('edit','prepare',hidden);
  }
  assert.equal(cli('explain','hide.private').ignored,true);
  reject('task','begin','Ignored','future.private');
  reject('diff',file,'--output',path('.git/patch.txt'));
  assert.ok(!existsSync(path('.git/patch.txt')));
  assert.ok(status.paths.includes('tracked.txt'));
  assert.equal(cli('status','--','-dash.md').files[0].item,'added');
  assert.equal(cli('status','--path','src','--ext','txt').summary.total,1);
  assert.equal(cli('status','--summary',file).summary.total,1);
  assert.match(run(['diff','--staged',file]),/\+only in index/);
  assert.match(run(['diff','--unstaged',file]),/-only in index/);
  assert.match(run(['diff',file]),/-original/);
  assert.match(cli('diff','--json',file).files[0].patch,/\+SAMPLE_DIRTY/);
  assert.equal(cli('history',file)[0].commit,head);
  assert.equal(cli('history','--limit','1')[0].message,'fixture');
  cli('review',file,'--save','point');
  assert.equal(cli('status','--since','point').summary.total,0);
  assert.equal(cli('status','--expected-head',head).head,head);
  reject('status','--expected-head','HEAD');
  reject('diff','../outside'); reject('task','begin','Bad','.git/config');
  assert.deepEqual(readFileSync(path('.git/index')),before);
  assert.equal(git('rev-parse','HEAD'),head);
  for(const file of readdirSync(join(repo,'reviews'))) {
    assert.ok(!readFileSync(join(repo,'reviews',file),'utf8').includes('SAMPLE_DIRTY_TEXT_5372'));
  }
  assert.ok(!existsSync(join(client,'backups')));
});

scenario('mixed index state, stale review and edit guards, external commits and explicit task close',
({cli,run,put,read,git,commit,path,prepare,reject,env,peer,owner})=>{
  put('a.txt','A\n');
  const first=commit('a.txt');
  cli('task','begin','Do','--allow-optimistic','a.txt');
  put('a.txt','B\n');
  const draft=prepare('a.txt');
  writeFileSync(draft.prepared,'peer edit\n');
  const proof=cli('review','a.txt').fingerprint;
  git('add','a.txt');
  assert.notEqual(cli('review','a.txt').fingerprint,proof);
  reject('edit','apply','a.txt','--from',draft.prepared);
  assert.equal(read('a.txt'),'B\n');
  put('a.txt','A\n');
  assert.equal(cli('status','a.txt').files[0].code,'MM');
  assert.match(run(['diff','--staged','a.txt']),/\+B/);
  assert.match(run(['diff','--unstaged','a.txt']),/\+A/);
  put('a.txt','B\n');
  cli('task','finish','Do','a.txt','--strict');
  const checkpoint=cli('review','a.txt').fingerprint;
  cli('task','checkpoint','Do','--fingerprint',checkpoint);
  const last=commit('a.txt');
  assert.notEqual(last,first);
  const check=JSON.parse(run(['task','check','Do','--strict'],3));
  assert.ok(check.files[0].reasons.includes('git-head-changed'));
  reject('task','checkpoint','Do','--fingerprint',checkpoint);
  reject('task','close','Do','--expected-head',first);
  env.SLATE_SESSION_ID=peer;
  reject('task','close','Do','--expected-head',last);
  env.SLATE_SESSION_ID=owner;
  assert.ok(cli('task','close','Do','--expected-head',last).closed);
  assert.equal(cli('task','list').total,0);
  assert.equal(cli('log').length,2);
  assert.equal(git('status','--porcelain'),'');
  assert.equal(readFileSync(path('a.txt'),'utf8'),'B\n');
});

scenario('real Git merge conflicts block edits, fingerprints and claims',({git,commit,cli,project,env,put,reject,read,run})=>{
  put('merge.txt','base\n');commit('merge.txt');
  git('switch','-qc','peer');
  put('merge.txt','peer\n');commit('merge.txt');
  git('switch','-q','main');
  put('merge.txt','main\n');commit('merge.txt');
  cli('task','begin','Agent','merge.txt');
  const merge=spawnSync('git',['merge','peer'],{cwd:project,env,windowsHide:true});
  assert.equal(merge.status,1);
  const initial=read('merge.txt');
  const result=cli('status');
  assert.equal(result.files[0].code,'UU');
  assert.equal(result.files[0].conflicted,true);
  assert.equal(cli('review','merge.txt').fingerprint,null);
  assert.equal(cli('review','merge.txt').files[0].fingerprint,null);
  reject('review','merge.txt','--save','conflicted');
  reject('optimistic','prepare','merge.txt');
  reject('cl','claim','Agent','merge.txt');
  const report=JSON.parse(run(['task','finish','Agent','merge.txt','--strict'],3));
  assert.equal(report.claimed,0);
  assert.ok(report.files[0].reasons.includes('git-conflict'));
  assert.equal(read('merge.txt'),initial);
  assert.ok(git('ls-files','-u').includes('merge.txt'));
});

scenario('linked worktrees, detached HEAD and session-local task state',({git,commit,cli,put,client,project,env,repo})=>{
  put('a.md','base');const head=commit('a.md');
  cli('task','begin','Main','a.md');
  const linked=join(dirname(project),'linked');
  git('worktree','add','--detach',linked,head);
  function other(...args){
    const r=spawnSync('dotnet',[join(client,'app/Slate.dll'),'--cli','--project',linked,...args],{env,encoding:'utf8',windowsHide:true});
    assert.equal(r.status,0,r.stderr);
    return JSON.parse(r.stdout);
  }
  assert.notEqual(other('register',linked).repo,repo);
  assert.equal(other('status').branch,null);
  assert.equal(other('task','list').total,0);
  assert.equal(cli('task','list').total,1);
});

scenario('two agents resolve a cycle while retaining the other open request',({cli,put,env,peer,owner,reject})=>{
  const task=(...args)=>cli('task',...args);
  task('begin','Left','l.md');
  env.SLATE_SESSION_ID=peer;
  task('begin','Right','r.md');
  const a=String(task('request','Right','Left','l.md','create','--wait').id);
  env.SLATE_SESSION_ID=owner;
  const b=String(task('request','Left','Right','r.md','create','--wait').id);
  assert.equal(task('board').cycles[0].suggestions[0].remaining,0);
  reject('task','reply','Right',b,'done');
  reject('task','close','Left','--expected-head','unborn');
  assert.equal(task('resolve',a).step.action,'fix');
  task('reply','Left',a,'fix');
  assert.equal(task('board').cycles.length,1);
  put('l.md','done');
  task('reply','Left',a,'done');
  env.SLATE_SESSION_ID=peer;
  assert.equal(task('board').cycles.length,0);
  assert.equal(task('inbox','Right').mail.incoming,1);
  put('r.md','done');
  task('reply','Right',b,'done');
  assert.equal(task('inbox','Left').mail.waiting,0);
});

scenario('staged deletions with untracked replacements preserve both sides',({git,commit,cli,put,run})=>{
  put('note.md','once\n');commit('note.md');
  git('rm','--cached','note.md');
  put('note.md','twice\n');
  const file=cli('status').files[0];
  assert.equal(file.code,'D?');
  assert.ok(file.staged && file.unstaged);
  assert.match(run(['diff','--staged','note.md']),/-once/);
  assert.match(run(['diff','note.md']),/\+twice/);
});

scenario('one-time keys follow the target Git state across external commits',({git,commit,cli,put,run})=>{
  const file='grant.md';
  put(file,'old\n');commit(file);
  cli('task','begin','Lead',file);
  const grant=()=>cli('optimistic','allow','Lead',file).key;
  const check=['optimistic','check',file,'--copy','--key-stdin'];
  const original=grant();
  put('other.txt','other');commit('other.txt');
  run(check,0,original);
  put(file,'new\n');git('add',file);
  run(check,1,original);
  const staged=grant();
  commit(file);
  run(check,1,staged);
});

scenario('reviews distinguish pending and staged deletions without storing a file copy',({git,commit,cli,put,path})=>{
  put('gone.md','base');commit('gone.md');
  cli('task','begin','Remove','gone.md');
  unlinkSync(path('gone.md'));
  const review=cli('review','gone.md','--save','deletion');
  assert.equal(cli('status','--since','deletion').summary.total,0);
  cli('task','finish','Remove','gone.md','--strict');
  cli('task','checkpoint','Remove','--fingerprint',review.fingerprint);
  assert.equal(cli('task','check','Remove','--strict').conflicts,0);
  git('add','gone.md');
  assert.equal(cli('status','--since','deletion').summary.total,1);
  assert.ok(cli('task','check','Remove').files[0].reasons.includes('changed-since-review'));
  cli('review','gone.md','--save','staged');
  assert.equal(cli('status','--since','staged').summary.total,0);
});

