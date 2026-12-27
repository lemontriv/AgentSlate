import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {basename,join} from 'node:path';
import {existsSync,readFileSync,writeFileSync,utimesSync} from 'node:fs';
import {setTimeout as sleep} from 'node:timers/promises';
import {cleanupIndex, scenario} from './fixture.mjs';

async function connect(client,child,project) {
  const file=join(client,'data/git/webview/EBWebView/DevToolsActivePort');
  let stage='waiting for the WebView2 debugging port';
  for(let i=0;i<450;i++){
    await sleep(100);
    if(child.exitCode!==null) throw Error('AgentSlate exited during startup: '+child.exitCode);
    // WebView2 holds an exclusive lock while publishing DevToolsActivePort.
    let record;
    try { record=readFileSync(file,'utf8'); }
    catch(error) {
      if(error.code==='ENOENT' || error.code==='EBUSY') continue;
      throw error;
    }
    if(!record.includes('\n')) continue;
    const port=Number(record.split('\n')[0]);
    if(!port) continue;
    stage='waiting for the AgentSlate document';
    const pages=await (await fetch('http://127.0.0.1:'+port+'/json/list')).json();
    const page=pages.find(p=>p.url.startsWith('https://standalone.slate.local/'));
    if(!page) continue;
    const socket=new WebSocket(page.webSocketDebuggerUrl);
    await once(socket,'open',{signal:AbortSignal.timeout(5000)});
    // CDP can advertise the target while the initial document is still being replaced.
    // Only retry the read-only readiness check, never replay UI actions.
    stage='waiting for the project board to finish loading';
    try {
      for(let attempt=0;attempt<300;attempt++){
        if(child.exitCode!==null) throw Error('AgentSlate exited during startup: '+child.exitCode);
        try {
          const ready=await send(socket,'Runtime.evaluate',{
            expression:`location.origin==='https://standalone.slate.local' &&
              document.readyState==='complete' && document.querySelector('#refresh')?.disabled===false &&
              document.querySelector('#projects')?.value===${JSON.stringify(project)} &&
              !!document.querySelector('#board-tasks .board-row')`,
            returnByValue:true
          });
          if(ready)return socket;
        } catch(error) {
          if(!/Execution context was destroyed|Cannot find context with specified id/i.test(error.message))throw error;
        }
        await sleep(100);
      }
      throw Error('Timeout '+stage);
    } catch(error) {
      socket.close();
      throw error;
    }
  }
  const profile=join(client,'data/git/webview/EBWebView');
  throw Error('Timeout '+stage+' (WebView2 profile created: '+existsSync(profile)+')');
}

let serial=0;
function send(socket,method,params) {
  return new Promise((resolve,reject)=>{
    const id=++serial;
    const timer=setTimeout(()=>reject(Error('Timeout: '+method)),30000);
    socket.onmessage=e=>{
      const reply=JSON.parse(e.data);
      if(reply.id!==id) return;
      clearTimeout(timer);
      if(reply.error) reject(Error(reply.error.message));
      else if(reply.result.exceptionDetails) reject(Error(reply.result.exceptionDetails.exception?.description));
      else resolve(reply.result.result?.value);
    };
    socket.send(JSON.stringify({id,method,params}));
  });
}

// Runs inside the disposable WebView. Interact with visible controls only.
async function board(stage,manual,id,extra){
  const wait=async (predicate,label)=>{
    for(let n=0;n<160;n++){
      const result=predicate();
      if(result) return result;
      await new Promise(resolve=>setTimeout(resolve,75));
    }
    throw Error('Timed out: '+label+' '+document.querySelector('#dialog-error')?.textContent);
  };
  const get=selector=>wait(()=>{
    const el=document.querySelector(selector);
    return el && !el.disabled && el.getClientRects().length && el;
  },selector);
  const click=async selector=>(await get(selector)).click();
  const set=async (selector,value)=>{
    const el=await get(selector);
    el.value=value;
    el.dispatchEvent(new Event('change',{bubbles:true}));
    if(el.value!==value) throw Error('Could not set '+selector);
  };
  const confirm=async ()=>{
    if(manual) await click('#board-direct');
    await click('#dialog-confirm');
    await wait(()=>!document.querySelector('#dialog').open,'close dialog');
    await get('#refresh');
  };
  if(stage==='workspace'){
    const has=(selector,text)=>wait(()=>document.querySelector(selector)?.textContent.includes(text),text);
    await click('[data-view="changes"]');
    await click('[data-file="tracked.md"]');
    await has('#patch','+work version');
    await click('[data-side="index"]');
    await has('#patch','+index version');
    await click('[data-side="worktree"]');
    await has('#patch','-index version');
    await click('[data-view="history"]');
    await has('#history','fixture');
    await click('#start');
    await set('#task-name','Workspace');
    await set('#task-paths','planned.md');
    await click('#dialog-confirm');
    await has('#board-tasks','Workspace');
    await click('#check');
    await set('#check-name','Workspace');
    await click('#dialog-confirm');
    await has('#report',manual?'충돌':'Conflicts');
    await click('#release-task');
    await has('#dialog-title','Workspace');
    await click('#dialog-confirm');
    await wait(()=>!document.querySelector('#dialog').open,'release task dialog');
    await wait(()=>!document.querySelector('#board-tasks').textContent.includes('Workspace'),'release task');
    return document.documentElement.lang;
  }
  if(stage==='start'){
    await click('#task-board');
    await get('#board-alerts [data-cycle]');
    await wait(()=>document.querySelector('#board-alerts').textContent.includes('<schema>'),'build reason');
    await click('[data-build-release]');
    await confirm();
    await wait(()=>!document.querySelector('[data-build-release]'),'release build hold');
    await click('#board-refresh');
    await click('#refresh');
    await get('[data-next="'+id+'"]');
    return [innerWidth,innerHeight];
  }
  // No refresh before the externally added request arrives through the poll.
  await get('[data-next="'+extra+'"]');
  document.dispatchEvent(new KeyboardEvent('keydown',{key:'F5',bubbles:true}));
  await get('#refresh');
  await click('[data-cycle]');
  await click('[data-step="'+id+'"]');
  const copy=await get('[data-copy-step="0"]');
  let copied;
  Object.defineProperty(navigator,'clipboard',{value:{writeText:async text=>{copied=text;}}});
  copy.click();
  if(!copied?.includes('task resolve '+id)) throw Error('Incorrect resolution command');
  await click('#dialog-close');
  if(manual){
    await click('[data-cancel="'+extra+'"]');
    await confirm();
    await click('#board-create');
    if(document.querySelectorAll('#board-path').length!==1) throw Error('Ambiguous request path');
    await set('#board-from','Editor');
    await set('#board-to','Art');
    await set('#board-path','image.md');
    await set('#board-message','manual change');
    await click('#dialog-confirm');
    await get('#dialog-error:not(:empty)');
    await confirm();
    await click('#board-requests [data-cancel]');
    await confirm();
    await click('[data-mail="closed"]');
    await get('#board-requests details');
    await click('[data-mail="in"]');
  }
  const reply=await get('[data-reply="'+id+'"]');
  if(!reply.closest('article').textContent.includes('<review>')) throw Error('Request markup lost');
  reply.click();
  await set('#board-answer','done');
  if(document.querySelector('#board-direct-label').hidden===manual) throw Error('Incorrect actor');
  await confirm();
  await wait(()=>!document.querySelector('[data-cycle]'),'cycle cleared');
  return true;
}

function cleanupFixture({prepare,put,apply,cli,scratch}){
  const file='cleanup.md';
  put(file,'a\nb\nc');
  const merged=prepare(file);
  writeFileSync(merged.prepared,'draft\nb\nc');
  put(file,'a\nb\nexternal');
  assert.ok(apply(file,merged).merged);
  const dirty=prepare(file);
  writeFileSync(dirty.prepared,'saved');
  apply(file,dirty);
  writeFileSync(dirty.prepared,'unsaved');
  put('big.txt','x'.repeat(1048577));
  const big=cli('optimistic','check','big.txt','--copy');
  assert.ok(!big.baseline);
  const orphan=join(scratch,'Slate-'+ 'a'.repeat(32)+'-'+'A'.repeat(32)+'.md');
  writeFileSync(orphan,'orphan');
  writeFileSync(orphan+'.base','private');
  const age=name=>utimesSync(name,new Date(0),new Date(0));
  const index=cleanupIndex(scratch);
  for(const item of [big,dirty,merged]){
    age(item.prepared);
    if(item.baseline) age(item.baseline);
    age(join(index,basename(item.prepared)+'.json'));
  }
  age(orphan);
  age(orphan+'.base');
  cli('status');
  assert.ok(existsSync(merged.prepared) && existsSync(big.prepared));
  return ()=>{
    for(const file of [merged.prepared,merged.baseline,big.prepared]) assert.ok(!existsSync(file),basename(file));
    assert.ok(existsSync(dirty.baseline));
    assert.equal(readFileSync(dirty.prepared,'utf8'),'unsaved');
    assert.equal(readFileSync(orphan,'utf8'),'orphan');
    assert.equal(readFileSync(orphan+'.base','utf8'),'private');
  };
}

for(const manual of [false,true]) scenario('WebView board and startup maintenance: '+(manual?'manual 840x620':'owner'),async fixture=>{
  const {cli,env,owner,peer,project,client,put}=fixture;
  const task=(...args)=>cli('task',...args);
  put('tracked.md','initial\n');
  fixture.commit('tracked.md');
  put('tracked.md','index version\n');
  fixture.git('add','tracked.md');
  put('tracked.md','work version\n');
  put('draft.md','draft');
  put('review.md','review');
  task('begin','Writer','draft.md');
  task('begin','Art','image.md');
  env.SLATE_SESSION_ID=peer;
  task('begin','Editor','review.md');
  task('build','Editor','hold','<schema>');
  task('request','Editor','Writer','draft.md','waiting','--wait');
  env.SLATE_SESSION_ID=owner;
  const {id}=task('request','Writer','Editor','review.md','<review>','--wait');
  env.SLATE_SESSION_ID=peer;
  for(const status of ['fix','allow','handoff','hold']) task('reply','Editor',String(id),status,'pending');
  const verifyCleanup=cleanupFixture(fixture);
  const guiEnv={...env,WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:'--remote-debugging-port=0'};
  if(manual){
    delete guiEnv.SLATE_SESSION_ID;
    delete guiEnv.CODEX_THREAD_ID;
    guiEnv.SLATE_LANG='ko';
  }
  const child=spawn(join(client,'app/Slate.exe'),['--project',project],{env:guiEnv,windowsHide:true});
  let socket;
  try {
    socket=await connect(client,child,project);
    if(manual) await send(socket,'Emulation.setDeviceMetricsOverride',{width:840,height:620,deviceScaleFactor:1,mobile:false});
    const exercise=(stage,extra)=>send(socket,'Runtime.evaluate',{
      expression:'('+board.toString()+')('+JSON.stringify(stage)+','+manual+','+id+','+extra+')',
      awaitPromise:true,returnByValue:true
    });
    const size=await exercise('start');
    if(manual) assert.deepEqual(size,[840,620]);
    verifyCleanup();
    const released=task('board').tasks.find(t=>t.name==='Editor').build;
    assert.equal(released.state,'clear');
    assert.equal(released.byUser,manual);
    env.SLATE_SESSION_ID=owner;
    const extra=task('request','Writer','Art','image.md','from CLI');
    assert.ok(await exercise('finish',extra.id));
    const inbox=task('inbox','Editor').requests;
    const ticket=inbox.find(r=>r.id===id);
    assert.equal(ticket.status,'done');
    assert.equal(ticket.note,'pending');
    assert.equal(ticket.history.length,6);
    assert.equal(ticket.history.at(-1).byUser,manual);
    if(manual){
      const created=inbox.find(r=>r.message==='manual change');
      assert.equal(created.path,'image.md');
      assert.equal(created.status,'cancel');
      assert.ok(created.history.every(h=>h.byUser));
    }
    assert.equal(task('board').cycles.length,0);
    assert.equal(await exercise('workspace'),manual?'ko':'en');
    assert.equal(fixture.git('show',':tracked.md'),'index version');
    assert.equal(fixture.read('tracked.md'),'work version\n');
  } finally {
    socket?.close();
    if(child.exitCode===null && child.signalCode===null){
      const ended=once(child,'exit');
      child.kill();
      await ended;
    }
  }
});

