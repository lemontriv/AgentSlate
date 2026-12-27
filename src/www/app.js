'use strict';
const $=id=>document.getElementById(id);
const esc=value=>String(value??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const native=window.chrome.webview;
const state={view:'board',info:null,files:[],busy:0,selected:'',side:'head'};
const pending=new Map();
let serial=0,refreshTimer,patchVersion=0,refreshVersion=0;

function rpc(command,payload={}) {
  const id=String(++serial);
  return new Promise((resolve,reject)=>{
    pending.set(id,{resolve,reject});
    native.postMessage({id,command,payload,root:state.info?.root});
  });
}

function message(text,error=false){
  $('progress').textContent=$('progress').title=text;
  $('progress').classList.toggle('error',error);
}

function guard(action){
  return async (...args)=>{
    state.busy++;
    $('refresh').disabled=true;
    try { await action(...args); }
    catch(e){
      if($('dialog').open) $('dialog-error').textContent=e.message;
      else message(e.message,true);
    } finally {
      state.busy--;
      $('refresh').disabled=!state.info || state.busy>0;
    }
  };
}

native.addEventListener('message',event=>{
  const response=event.data;
  if(response.type==='changed'){
    clearTimeout(refreshTimer);
    refreshTimer=setTimeout(()=>{if(!state.busy&&!$('dialog').open) void reload();},450);
    return;
  }
  const request=pending.get(response.id);
  if(!request)return;
  pending.delete(response.id);
  if(response.ok) request.resolve(response.result);
  else request.reject(Error(response.error));
});

function modal(title,content,confirm,apply){
  const dialog=$('dialog'),button=$('dialog-confirm');
  $('dialog-title').textContent=title;
  $('dialog-error').textContent='';
  $('dialog-body').innerHTML=content;
  button.hidden=!apply;
  button.textContent=confirm||ui('확인','OK');
  button.onclick=guard(async()=>{
    $('dialog-error').textContent='';
    button.disabled=true;
    $('dialog-close').disabled=true;
    try { await apply(); }
    finally { button.disabled=false; $('dialog-close').disabled=false; }
  });
  if(!dialog.open)dialog.showModal();
}
$('dialog-close').onclick=()=>$('dialog').close();

function renderDiff(view,text){
  const fragment=document.createDocumentFragment();
  for(const line of text.split('\n')){
    const span=document.createElement('span');
    if(line.startsWith('@@'))span.className='diff-hunk';
    else if(line.startsWith('+'))span.className='diff-plus';
    else if(line.startsWith('-'))span.className='diff-minus';
    span.textContent=line;
    fragment.append(span);
  }
  view.replaceChildren(fragment);
  view.scrollTop=0;
}
function fileCells(path){
  const f=state.files.find(file=>file.path===path);
  return '<td><button data-board-diff="'+esc(path)+'">'+esc(path)+'</button></td><td>'+esc(f?.code||'—')+'</td><td>'+esc(f?.group)+'</td>';
}
const board=setupTaskBoard({$,esc,state,rpc,guard,modal,fileCells,renderDiff});
$('board-wrap').onchange=()=>$('board-diff').classList.toggle('wrap',$('board-wrap').checked);

async function showPatch(){
  const version=++patchVersion;
  const file=state.files.find(f=>f.path===state.selected);
  $('filename').textContent=$('filename').title=file?.path||ui('변경 없음','No changes');
  $('related').disabled=!file;
  $('sides').hidden=!file;
  $('patch').replaceChildren();
  if(!file)return;
  if(file.code==='??')state.side='head';
  for(const b of document.querySelectorAll('[data-side]')){
    b.classList.toggle('active',b.dataset.side===state.side);
    b.disabled=file.code==='??' && b.dataset.side!=='head';
  }
  const result=await rpc('diff',{path:file.path,id:state.side});
  if(version===patchVersion)renderDiff($('patch'),result.text||ui('이 비교에 표시할 변경이 없습니다.','No changes in this comparison.'));
}

async function drawFiles(){
  const query=$('search').value.toLowerCase(),filter=$('filter').value;
  const files=state.files.filter(f=>f.path.toLowerCase().includes(query)&&(
    filter==='all' || (filter==='conflict'&&f.conflicted) || (filter==='staged'&& !'.?'.includes(f.code[0])) ||
    (filter==='unstaged'&&f.code[1]!=='.')));
  if(!files.some(f=>f.path===state.selected))state.selected=files[0]?.path||'';
  $('files').innerHTML=files.map(f=>'<button data-file="'+esc(f.path)+'" class="'+(state.selected===f.path?'active':'')+'">'+
    '<span class="code '+(f.conflicted?'conflict':'')+'">'+esc(f.code)+'</span><span class="clip" title="'+esc(f.path)+'">'+esc(f.path)+'</span>'+
    '<small class="clip">'+esc(f.group)+'</small></button>').join('')||'<p class="board-empty">'+ui('변경 없음','No changes')+'</p>';
  await showPatch();
}

async function refresh(focus){
  if(!state.info)return;
  const generation=++refreshVersion;
  const result=await rpc('status');
  if(generation!==refreshVersion)return;
  state.files=result.files;
  state.head=result.head;
  $('count').textContent=result.files.length;
  $('branch').textContent=result.branch||'detached HEAD';
  $('head').textContent=result.head.slice(0,10);
  $('head').title=result.head;
  if(state.view==='board'){
    if(focus===undefined)await board.refresh(true);
    else await board.open(focus);
  }else{
    await board.summary();
    if(state.view==='changes')await drawFiles();
    else{
      const commits=await rpc('history');
      $('history').innerHTML=commits.map(c=>'<article><code title="'+esc(c.commit)+'">'+esc(c.commit.slice(0,9))+'</code><b class="clip" title="'+esc(c.message)+'">'+
        esc(c.message)+'</b><span class="clip">'+esc(c.author)+'</span><time>'+esc(new Date(c.date).toLocaleString(english?'en-US':'ko-KR'))+'</time></article>').join('')||
        '<p class="board-empty">'+ui('아직 커밋이 없습니다.','No commits yet.')+'</p>';
    }
  }
  message(ui('Git 읽기 전용 · ','Git read-only · ')+new Date().toLocaleTimeString());
}
const reload=guard(()=>refresh());

async function view(name,focus){
  state.view=name;
  for(const b of document.querySelectorAll('[data-view]')){
    b.classList.toggle('active',b.dataset.view===name);
    $(b.dataset.view).hidden=b.dataset.view!==name;
  }
  await refresh(focus);
}
function projects(recent){
  $('projects').replaceChildren(new Option(ui('최근 프로젝트','Recent projects'),''));
  for(const root of recent)$('projects').add(new Option(root.split(/[\\/]/).pop(),root));
  $('projects').value=state.info?.root||'';
}
async function opened(result){
  if(!result)return projects([]);
  board.reset();
  state.info=result.info;
  state.selected='';
  $('search').value='';
  $('filter').value='all';
  $('workspace-path').textContent=$('workspace-path').title=state.info.root;
  projects(result.recent);
  $('welcome').hidden=true;
  document.querySelector('main').hidden=false;
  await view('board','');
}
$('choose').onclick=$('open').onclick=guard(async()=>{
  const result=await rpc('browse');
  if(result)await opened(result);
});
$('projects').onchange=guard(async()=>{
  const path=$('projects').value;
  try { if(path)await opened(await rpc('open',{path})); }
  finally { $('projects').value=state.info?.root||''; }
});
$('language').textContent=ui('English','한국어');
$('language').onclick=()=>native.postMessage({id:'language',command:'switchLanguage',payload:{}});
$('refresh').onclick=reload;
document.addEventListener('keydown',e=>{if(e.key==='F5'){e.preventDefault();if(!$('dialog').open)void reload();}});
for(const b of document.querySelectorAll('[data-view]'))b.onclick=guard(()=>view(b.dataset.view,''));
$('files').onclick=guard(async e=>{
  const b=e.target.closest('[data-file]');
  if(!b)return;
  state.selected=b.dataset.file;
  state.side='head';
  await drawFiles();
});
$('filter').onchange=guard(()=>{state.side={staged:'index',unstaged:'worktree'}[$('filter').value]||'head';return drawFiles();});
$('search').oninput=guard(drawFiles);
$('related').onclick=guard(()=>view('board',state.selected));
for(const b of document.querySelectorAll('[data-side]'))b.onclick=guard(()=>{state.side=b.dataset.side;return showPatch();});

$('start').onclick=()=>{
  const head=state.head;
  modal(ui('새 작업','New task'),'<label>'+ui('작업 이름','Task name')+'<input id="task-name" maxlength="80"></label>'+
    '<label>'+ui('상대 경로 · 한 줄에 하나, 폴더는 /로 끝냅니다.','Relative paths · one per line, end folders with /')+
    '<textarea rows="5" id="task-paths">'+esc(state.view==='changes'?state.selected:'')+'</textarea></label>',ui('시작','Start'),async()=>{
      const name=$('task-name').value.trim(),paths=$('task-paths').value.split('\n').map(p=>p.trim()).filter(Boolean);
      if(!name || !paths.length)throw Error(ui('작업 이름과 범위를 입력하세요.','Enter a task name and scope.'));
      await rpc('taskStart',{name,paths,head});
      $('dialog').close();
      await view('board','');
    });
};
$('check').onclick=guard(async()=>{
  const tasks=await rpc('tasks');
  if(!tasks.length)throw Error(ui('검사할 작업이 없습니다.','No active tasks.'));
  modal(ui('작업 검사','Check task'),'<select id="check-name">'+tasks.map(t=>'<option>'+esc(t.name)+'</option>').join('')+
    '</select><pre id="report"></pre><button id="release-task" hidden>'+ui('작업 종료…','Close task…')+'</button>',ui('검사','Check'),async()=>{
      $('release-task').hidden=true;
      const report=await rpc('taskCheck',{name:$('check-name').value});
      $('report').textContent=ui('충돌 ','Conflicts ')+report.conflicts+' · '+ui('준비 완료 ','Ready ')+report.ready+
        '\n'+report.files.map(f=>f.path+'  '+f.reasons.join(', ')).join('\n')+'\n'+Object.values(report.guidance).join('\n');
      const release=$('release-task');
      release.hidden=!report.canClose || report.name!==$('check-name').value;
      release.onclick=()=>modal(ui('작업 종료','Close task')+' · '+report.name,
        '<p>'+ui('이 작업의 배정을 모두 해제합니다. 작업 파일과 Git 인덱스는 유지합니다.',
          'Release all assignments for this task. Working files and the Git index will be preserved.')+'</p>',
        ui('배정 해제','Release assignments'),async()=>{
          await rpc('taskClose',{name:report.name,head:report.head});
          $('dialog').close();
          await view('board','');
        });
    });
  $('check-name').onchange=()=>{
    $('release-task').hidden=true;
    $('report').textContent='';
  };
});
void guard(async()=>{
  const {recent,workspace}=await rpc('bootstrap');
  projects(recent);
  if(workspace)await opened(workspace);
})();

