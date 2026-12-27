'use strict';
function setupTaskBoard({$,esc,state,rpc,guard,modal,fileCells,renderDiff}) {
  const phases={editing:ui('편집 중','Editing'),verifying:ui('검증 중','Verifying'),verified:ui('검증 완료','Verified'),ready:ui('준비 완료','Ready'),blocked:ui('진행 중단','Blocked')};
  const replies={fix:ui('직접 수정','Fix directly'),allow:ui('편집 허용 의사','Offer access'),handoff:ui('인계 의사','Offer handoff'),hold:ui('보류','On hold'),reject:ui('거절','Reject'),done:ui('완료','Done')};
  const labels={...replies,open:ui('요청','Request'),cancel:ui('취소','Cancel'),expired:ui('작업 종료','Task closed')};
  const boxes={in:ui('받은 요청','Inbox'),out:ui('보낸 요청','Sent'),closed:ui('처리 완료','Resolved')};
  const filter=$('board-filter'),panel=$('board'),time=$('board-time');
  const stamp=value=>new Date(value).toLocaleString(english ? 'en-US' : 'ko-KR');
  const age=value=>{
    const minutes=Math.floor((Date.now()-Date.parse(value))/60000);
    return minutes<1?ui('방금','Just now'):minutes<60?minutes+ui('분 전',' min ago'):minutes<1440?Math.floor(minutes/60)+ui('시간 전',' h ago'):Math.floor(minutes/1440)+ui('일 전',' d ago');
  };
  const options=items=>items.map(v=>`<option value="${esc(v)}">${esc(v)}</option>`).join('');
  const choices=items=>Object.entries(items).map(([key,title])=>`<option value="${key}">${title}</option>`).join('');
  const available=t=>t.canAct||data.userWindow;
  const task=name=>data.tasks.find(t=>t.name===name);
  let data,summaryVersion,box='in',epoch=0,focusPath='';
  let selectedPath='',diffRequest=0,displayedFiles;
  function selectFile(path){
    selectedPath=path;
    $('board-detail').hidden=!path;
    for(const button of panel.querySelectorAll('[data-board-diff]'))
      button.closest('tr').classList.toggle('selected',button.dataset.boardDiff===path);
  }
  function closeDiff(){
    diffRequest++;
    selectFile('');
    $('board-diff').replaceChildren();
  }
  async function showDiff(path){
    const request=++diffRequest,view=$('board-diff'),basis=$('board-basis');
    selectFile(path);
    $('board-file').textContent=path.split('/').pop();
    $('board-file').title=basis.textContent=path;
    view.textContent=ui('변경 내용 읽는 중…','Loading changes…');
    view.scrollTop=view.scrollLeft=0;
    try{
      const result=await rpc('diff',{path});
      if(request!==diffRequest)return;
      if(result.binary){view.textContent=result.notice;return;}
      basis.textContent+=' · HEAD → '+ui('작업 트리','Worktree');
      renderDiff(view,result.text || ui('텍스트 변경 없음','No text changes'));
      const first=view.querySelector('.diff-plus,.diff-minus');
      if(first)view.scrollTop=first.getBoundingClientRect().top-view.getBoundingClientRect().top-view.clientHeight/2;
    }catch(e){if(request===diffRequest)view.textContent=e.message;}
  }
  function reset(){
    epoch++;
    closeDiff();
    data=summaryVersion=null;
    focusPath='';
    $('board-focus').hidden=true;
    box='in';
    filter.replaceChildren();
    for(const id of ['board-tasks','board-requests','board-summary','board-alerts','board-time','board-count']) $(id).replaceChildren();
    $('board-count').hidden=true;
    $('board-create').disabled=true;
  }
  function badge(tasks,cycles,version){
    const count=$('board-count');
    summaryVersion=version;
    count.hidden=false;
    count.textContent=cycles?ui('교착 ','Deadlock ')+cycles:tasks;
    count.classList.toggle('danger',!!cycles);
    count.title=cycles?ui('순환 대기 감지','Wait cycle detected'):ui('활성 작업 수','Active task count');
  }
  async function summary(){
    const token=epoch;
    try{
      const result=await rpc('boardSummary',{fingerprint:summaryVersion});
      if(token===epoch&&!result.unchanged)badge(result.count,result.cycles,result.version);
    }catch{
      if(token===epoch){summaryVersion=null;$('board-count').hidden=true;}
    }
  }
  function drawTasks(){
    const active=data.requests.filter(r=>r.open);
    badge(data.tasks.length,data.cycles.length,data.version);
    $('board-summary').textContent=`${ui("활성 작업","Active tasks")} ${data.tasks.length} · ${ui("공유 파일","Shared files")} ${Object.keys(data.shared).length} · ${ui("요청","Request")} ${active.length} · ${ui("순환 대기","Wait cycles")} ${data.cycles.length}`;
    $('board-alerts').innerHTML=data.cycles.map(c=>`<div class="tool-warning"><b>${ui("순환 대기","Wait cycles")} · ${esc(c.members.join(', '))} (#${c.requests.join(', #')})</b>
      <button data-cycle="${c.requests[0]}">${ui("해결 후보","Suggested fixes")}</button></div>`).join('');
    $('board-summary').textContent+=data.canBuild?ui(' · 빌드 가능',' · Build available'):ui(' · 빌드 대기',' · Build unavailable');
    data.tasks.forEach((t,i)=>{
      if(!t.build || t.build.state==='clear')return;
      const running=t.build.state==='running';
      $('board-alerts').insertAdjacentHTML('beforeend',`<div class="tool-warning">
        <b>${running?ui('빌드 중','Building'):ui('빌드 보류','Build on hold')} · ${esc(t.name)}</b>
        ${esc(t.build.reason||'')} · ${stamp(t.build.reported)}
        <button data-build-release="${i}" ${available(t)?'':'disabled'}>${running?ui('빌드 종료 기록','Mark build finished'):ui('보류 해제','Clear hold')}</button></div>`);
    });
    let matches=0;
    const rows=data.tasks.map((t,i)=>{
      let relation='';
      if(focusPath){
        const assigned=t.assigned.includes(focusPath);
        if(!assigned && !t.scope.includes(focusPath))return '';
        matches++;
        relation=assigned?ui('CL 배정','CL assignment'):ui('작업 범위','Task scope');
        if(t.shared.includes(focusPath))relation+=ui(' · 공유',' · Shared');
      }
      const phase=t.deadlock?ui('교착','Deadlock'):t.waiting.length?ui('대기 중','Waiting'):phases[t.progress?.phase]||ui('미보고','No update');
      const reason=t.waiting.map(w=>`#${w.id} → ${w.to} · ${w.path} · ${w.message}`).join('\n');
      const purpose=reason||t.progress?.purpose||'—';
      const tone=t.deadlock?'danger':t.waiting.length||phase===ui('진행 중단','Blocked')?'wait':t.progress?'live':'';
      const info=[[ui('CL 배정','CL assignment'),'assigned'],[ui('범위','Scope'),'scope'],[ui('공유','Shared'),'shared'],[ui('폴더','Folder'),'folders'],[ui('제외','Excluded'),'excluded']]
        .filter(([,key])=>t[key].length).map(([title,key],index)=>{
          const list=key==='folders'||key==='excluded'?`<pre>${t[key].map(esc).join('\n')}</pre>`
            :`<table class="board-files" aria-label="${title}"><tbody data-list="${key}"></tbody></table>`;
          return `<details data-section="${key}" ${index===0?'open':''}><summary>${title} ${t[key].length}</summary>${list}</details>`;
        }).join('');
      return `<div class="board-row">
        <button class="board-line" data-expand="${i}" aria-expanded="false">
          <b title="${esc(t.name)}">${esc(t.name)}</b><span class="board-phase ${tone}">${phase}</span><span>${relation?`<span class="board-match">${relation}</span> · `:''}${esc(purpose)}</span>
          <span>${t.assigned.length} / ${t.scope.length}</span><span>${t.shared.length}</span>
          <time datetime="${t.updated}" title="${stamp(t.updated)}">${age(t.updated)}</time>
        </button>
        <div class="board-detail" hidden>
          <div class="board-bar"><b>${esc(t.name)}</b><small>${t.managed?ui('대화 담당','Session owner'):ui('일반 작업','Regular task')}</small>
            <button data-inbox="${i}">${ui("요청함","Requests")}</button><button data-progress="${i}" ${available(t)?'':'disabled'}>${ui("진행 보고","Report progress")}</button></div>
          ${t.progress?`<p>${phases[t.progress.phase]} · ${esc(t.progress.purpose)} · ${stamp(t.progress.reported)} · ${t.progress.byUser?ui('사용자','User'):ui('담당 작업','Owning task')}</p>`:''}
          ${reason?`<p>${esc(reason)}</p>`:''}${info}
        </div></div>`;
    }).join('');
    $('board-tasks').innerHTML=rows?`<div class="board-line board-head"><span>${ui("작업명","Task name")}</span><span>${ui("상태","Status")}</span><span>${ui("목적","Goal")} / ${ui("대기 사유","Waiting for")}</span><span>${ui("배정","Assigned")} / ${ui("범위","Scope")}</span><span>${ui("공유","Shared")}</span><span>${ui("최근 활동","Last active")}</span></div>${rows}`:'<p class="board-empty">'+ui("새 작업을 눌러 시작하세요","Select New task to get started")+'.</p>';
    if(focusPath){
      $('board-matches').textContent=ui('관련 작업 ','Related tasks ')+matches+ui('개','');
      if(!matches)$('board-tasks').innerHTML='<p class="board-empty">'+ui("이 파일이 배정되거나 범위에 포함된 활성 작업이 없습니다","No active tasks own or cover this file")+'.</p>';
    }
    const selected=filter.value;
    filter.innerHTML='<option value="">'+ui("전체 작업","All tasks")+'</option>'+options(data.tasks.map(t=>t.name));
    if(task(selected)) filter.value=selected;
    $('board-create').disabled=data.tasks.length<2||!data.tasks.some(available);
  }
  function drawMail(){
    const name=filter.value;
    const rows=data.requests.filter(r=>!name||r.from===name||r.to===name);
    const groups={in:rows.filter(r=>r.open&&(!name||r.to===name)),out:rows.filter(r=>r.open&&(!name||r.from===name)),closed:rows.filter(r=>!r.open)};
    if(!name)groups.out.sort((a,b)=>a.from.localeCompare(b.from));
    for(const button of panel.querySelectorAll('[data-mail]')){
      const key=button.dataset.mail;
      button.textContent=`${boxes[key]} ${groups[key].length}`;
      button.setAttribute('aria-pressed',String(box===key));
    }
    $('board-requests').innerHTML=groups[box].map(r=>{
      const events=(r.history||[]).map(e=>`<li>${stamp(e.time)} · ${e.byUser==null?ui('기존 기록','Previous record'):e.byUser?ui('사용자','User'):ui('담당 작업','Owning task')} · ${labels[e.status]} ${esc(e.note||'')}</li>`).join('');
      const actions=r.open?`${available(task(r.to))?`<button data-reply="${r.id}">${ui("답변","Reply")}</button>`:ui('담당 대화에서 답변','Reply in owner session')}
        <button data-next="${r.id}">${ui("처리 방법","Actions")}</button>
        ${available(task(r.from))?`<button data-cancel="${r.id}">${ui("요청 취소","Cancel request")}</button>`:''}`:'';
      return `<article class="board-ticket">
        <div><b>#${r.id} · ${box==='out'?esc(r.from)+' → '+esc(r.to):esc(r.to)+' ← '+esc(r.from)}</b>
          <span class="board-phase ${r.waiting?'wait':''}">${r.waiting?ui('대기 · ','Waiting · '):''}${r.status==='open'?ui('미응답','No reply'):labels[r.status]}</span>
          <small>${stamp(r.updated)}</small><p>${esc(r.path)} · ${esc(r.message)}</p>
          ${r.note?`<p>${ui("메모","Note")} · ${esc(r.note)}</p>`:''}
          ${events?`<details><summary>${ui("처리 이력","Activity")}</summary><ol>${events}</ol></details>`:''}</div>
        <div class="board-controls">${actions}</div></article>`;
    }).join('')||'<p class="board-empty">'+ui("해당 요청이 없습니다","No matching requests")+'.</p>';
  }
  function open(path){
    // Board versions track pending state, so a different lookup needs a fresh snapshot.
    if(path!==focusPath){
      reset();
      focusPath=path;
      $('board-focus').hidden=!path;
      $('board-focus-path').textContent=$('board-focus-path').title=path;
      $('board-matches').textContent=ui('관련 작업 확인 중…','Checking related tasks…');
      $('board-tasks').scrollTop=0;
    }
    return refresh();
  }
  async function refresh(reloadDiff=false){
    if(!state.info||state.view!=='board')return;
    const token=++epoch;
    try{
      const result=await rpc('taskBoard',{fingerprint:data?.version,path:focusPath||undefined});
      if(token!==epoch||state.view!=='board')return;
      const filesChanged=displayedFiles!==state.files;
      if(result.unchanged && !filesChanged)badge(data.tasks.length,data.cycles.length,data.version);
      else{
        const scroll=$('board-tasks').scrollTop,expanded=new Map();
        for(const b of panel.querySelectorAll('[data-expand][aria-expanded=true]')){
          const sections=[...b.nextElementSibling.querySelectorAll('details[open]')];
          expanded.set(data.tasks[b.dataset.expand].name,sections.map(el=>el.dataset.section));
        }
        if(!result.unchanged)data=result;
        displayedFiles=state.files;
        drawTasks();
        drawMail();
        for(const b of panel.querySelectorAll('[data-expand]')){
          const sections=expanded.get(data.tasks[b.dataset.expand].name);
          if(!sections)continue;
          toggle(b);
          for(const el of b.nextElementSibling.querySelectorAll('details'))el.open=sections.includes(el.dataset.section);
        }
        $('board-tasks').scrollTop=scroll;
        if(selectedPath && !panel.querySelector('tr.selected'))closeDiff();
      }
      for(const el of panel.querySelectorAll('time'))el.textContent=age(el.dateTime);
      time.textContent=ui('확인 ','Checked ')+new Date().toLocaleTimeString(english ? 'en-US' : 'ko-KR');
      if(selectedPath && (filesChanged||reloadDiff))await showDiff(selectedPath);
    }catch(e){
      if(token!==epoch)return;
      if(focusPath && !data)$('board-matches').textContent=ui('관련 작업 확인 실패','Could not check related tasks');
      time.textContent=ui('갱신 실패 · ','Refresh failed · ')+e.message;
    }
  }
  function toggle(button){
    const detail=button.nextElementSibling;
    detail.hidden=!detail.hidden;
    button.setAttribute('aria-expanded',String(!detail.hidden));
    if(detail.hidden)return;
    const t=data.tasks[button.dataset.expand];
    for(const list of detail.querySelectorAll('[data-list]:empty')){
      list.innerHTML=t[list.dataset.list].map(path=>`<tr class="${path===selectedPath?'selected':''}">${fileCells(path,true)}</tr>`).join('');
    }
  }
  function edit(title,content,action,actor,fields,caption){
    const snapshot=data;
    epoch++;
    modal(title,content+`<p id="board-actor"></p>
      <label id="board-direct-label" hidden><input type="checkbox" id="board-direct"> ${ui("담당 대화를 대신해 사용자 직접 처리로 기록합니다","This action will be recorded as a manual override on behalf of the owning session")}.</label>`,caption,async()=>{
      const name=actor(),direct=$('board-direct').checked;
      if(!$('board-direct-label').hidden&&!direct)throw Error(ui('사용자 직접 처리를 확인하세요.','Confirm manual override.'));
      await rpc('boardAction',{name,id:action,paths:fields(),direct,fingerprint:snapshot.version});
      $('dialog').close();
      if(action==='request')box='out';
      await refresh();
      if(action==='request'){filter.value=name;drawMail();}
    });
    const update=()=>{
      const t=task(actor());
      $('board-direct-label').hidden=t.canAct;
      $('board-direct').checked=false;
      $('board-actor').textContent=actor()+' · '+(data.userWindow?ui('사용자 직접 처리','Manual override'):ui('담당 대화','Owner session'));
    };
    update();
    return update;
  }
  function create(){
    const names=data.tasks.map(t=>t.name);
    const from=()=>$('board-from').value;
    const update=edit(ui('요청 작성','New request'),`<label>${ui("보낸 작업","From task")}<select id="board-from">${options(data.tasks.filter(available).map(t=>t.name))}</select></label>
      <label>${ui("받는 작업","To task")}<select id="board-to"></select></label>
      <label>${ui("파일","File")}<input id="board-path" list="board-paths" placeholder="${ui("프로젝트 상대 경로","Project-relative path")}"></label><datalist id="board-paths"></datalist>
      <label>${ui("요청 내용","Request details")}<input id="board-message" maxlength="500"></label>
      <label><input type="checkbox" id="board-wait"> ${ui("해결될 때까지 작업 대기","Wait until resolved")}</label>`,'request',from,
      ()=>[$('board-to').value,$('board-path').value.trim(),$('board-message').value,...($('board-wait').checked?['--wait']:[])],ui('요청 등록','Send request'));
    const to=$('board-to');
    const paths=()=>{
      $('board-path').value='';
      $('board-paths').innerHTML=options(task(to.value).scope);
    };
    const receivers=()=>{
      update();
      to.innerHTML=options(names.filter(n=>n!==from()));
      paths();
    };
    if(filter.value&&available(task(filter.value)))$('board-from').value=filter.value;
    $('board-from').onchange=receivers;
    to.onchange=paths;
    receivers();
  }
  function respond(r,cancel){
    const context=`<p>${esc(r.from)} → ${esc(r.to)} · ${esc(r.path)}</p><p>${esc(r.message)}</p>`;
    if(cancel){
      edit(ui('요청 취소 #','Cancel request #')+r.id,context+'<p>'+ui("요청을 종료하고 대기를 해제합니다","Close the request and stop waiting")+'.</p>','cancel',()=>r.from,()=>[String(r.id)],ui('요청 취소','Cancel request'));
      return;
    }
    edit(ui('요청 #','Request #')+r.id,context+`<label>${ui("답변","Reply")}<select id="board-answer">${choices(replies)}</select></label>
      <label>${ui("메모","Note")}<input id="board-note" maxlength="500" placeholder="${ui("비워 두면 이전 메모 유지","Leave blank to keep the previous note")}"></label>
      <p>${ui("답변만으로 편집 권한이나 배정은 바뀌지 않습니다","Replies do not change edit permissions or assignments")}. ${ui("요청의 처리 방법에서 담당자 명령을 확인하세요","See Actions for owner commands")}.</p>`,'reply',()=>r.to,
      ()=>[String(r.id),$('board-answer').value,...($('board-note').value.trim()?[$('board-note').value]:[])],ui('답변 기록','Save reply'));
  }
  const steps={prepare:ui('낙관적 편집','Optimistic edit'),allow:ui('일회용 편집 허용','Allow one edit'),handoff:ui('인계 검토','Review handoff'),fix:ui('담당자 직접 수정','Owner edits directly'),check:ui('확인 필요','Review required')};
  async function showNext(id,cycle=false){
    const snapshot=data;
    const result=await rpc(cycle?'cycleAdvice':'requestAdvice',{id,fingerprint:snapshot.version});
    if(snapshot!==data)throw Error(ui('현황판이 바뀌었습니다. 다시 선택하세요.','Board changed. Select again.'));
    if(cycle){
      const rows=result.map(s=>`<article class="board-ticket"><div>
        <b>#${s.id} · ${esc(s.from)} → ${esc(s.to)} · ${steps[s.action]}</b>
        <p>${esc(s.path)} · ${esc(s.reason)}</p>
        <small>${ui("이 요청만 완료하면","Completing just this request")} ${s.remaining?ui('순환에 남는 작업 ','Tasks still in a cycle ')+s.remaining+ui('개',''):ui('이 그룹의 순환 해소','Resolves this cycle')}</small>
        </div><button type="button" data-step="${s.id}">${ui("처리 방법","Actions")}</button></article>`).join('');
      modal(ui('순환 대기 해결 후보','Suggested ways to break the cycle'),rows);
      for(const button of $('dialog-body').querySelectorAll('[data-step]'))
        button.onclick=guard(async()=>{$('dialog').close();await showNext(button.dataset.step);});
      return;
    }
    const s=result.step, hint=result.hint;
    const cmd='& $slate --project $project task resolve '+s.id;
    const commands=[cmd];
    let note=ui('실제 처리 후 요청함에서 답변을 기록하세요.','After acting, record a reply in Requests.');
    if(s.action==='handoff'){
      commands.push(cmd+' handoff');
      note=`${ui("인계 방향","Handoff direction")} · ${s.to} → ${s.from}. ${ui("미리보기에서 모든 참여 작업과 실제 변경을 확인하세요","Check all participants and actual changes in the preview")}. ${ui("확정하면 요청이 자동 종료되므로 완료 답변을 다시 보내지 마세요","Confirming closes the request automatically. Do not reply again")}.`;
    }else if(s.action==='allow'){
      commands.push('$grant = '+cmd+' allow --fingerprint '+result.fingerprint+' | ConvertFrom-Json');
      note=ui('담당 대화에서만 발급하세요. 키를 요청 메모에 남기지 마세요. 적용 후 완료를 확인하세요.','Issue only in the owning session. Never put the key in a request note. Confirm completion after applying.');
    }else if(s.action==='prepare')note=ui('요청자가 담당 정책을 다시 확인하고 optimistic prepare로 사본을 준비하세요.','The requester should check the policy again and run optimistic prepare.');
    modal(ui('요청 #','Request #')+s.id+' · '+steps[s.action],`
      <p>${esc(s.from)} → ${esc(s.to)} · ${esc(s.path)}</p><p>${esc(s.reason)}</p>
      <p>${ui("CL 배정","CL assignment")} · ${esc(hint.assigned||ui('없음','None'))} / ${ui("참여","Participants")} · ${esc(hint.participants.join(', ')||ui('없음','None'))}</p>
      <p>${esc(note)}</p>
      <p>${ui("PowerShell에서 $slate와 $project를 현재 AgentSlate 스크립트와 프로젝트 경로로 지정하세요","In PowerShell, set $slate and $project to the AgentSlate script and project paths")}.</p>
      ${commands.map((c,i)=>`<label>${i?ui('수신 담당자 · ','Receiving owner · ')+(s.action==='allow'?ui('키 발급','Issue key'):ui('인계 미리보기','Preview handoff')):ui('상태 확인','Check status')}
        <input readonly value="${esc(c)}"></label><button type="button" data-copy-step="${i}">${ui("명령 복사","Copy command")}</button>`).join('')}`);
    for(const button of $('dialog-body').querySelectorAll('[data-copy-step]'))
      button.onclick=guard(async()=>{await navigator.clipboard.writeText(commands[button.dataset.copyStep]);button.textContent=ui('복사됨','Copied');});
  }
  panel.onclick=guard(async e=>{
    const file=e.target.closest('.board-files tr')?.querySelector('[data-board-diff]');
    if(file)return showDiff(file.dataset.boardDiff);
    const b=e.target.closest('button');
    if(!b||!data)return;
    const d=b.dataset;
    if(b.id==='board-close')return closeDiff();
    if(d.cycle||d.next)return showNext(d.cycle||d.next,!!d.cycle);
    if(d.expand)toggle(b);
    if(d.buildRelease){
      const t=data.tasks[d.buildRelease],running=t.build.state==='running';
      edit(ui('빌드 상태 해제 · ','Release build status · ')+t.name,
        '<p>'+ui('실제 빌드나 불안정한 편집이 끝났는지 확인하세요. 이 작업은 실행 중인 프로세스를 중지하지 않습니다.',
          'Confirm the build or unsafe edit has ended. This does not stop a running process.')+'</p>',
        'build',()=>t.name,()=>[running?'finish':'clear'],ui('해제','Release'));
    }
    if(d.mail){box=d.mail;drawMail();}
    if(d.inbox){closeDiff();filter.value=data.tasks[d.inbox].name;box='in';drawMail();filter.focus();}
    if(d.reply||d.cancel)respond(data.requests.find(r=>String(r.id)===(d.reply||d.cancel)),!!d.cancel);
    if(d.progress){
      const t=data.tasks[d.progress];
      edit(ui('진행 보고 · ','Report progress · ')+t.name,`<label>${ui("단계","Stage")}<select id="board-phase">${choices(phases)}</select></label>
        <label>${ui("작업 목적","Task goal")}<input id="board-purpose" maxlength="500" value="${esc(t.progress?.purpose||'')}"></label>`,
        'progress',()=>t.name,()=>[$('board-phase').value,$('board-purpose').value],ui('보고 저장','Save update'));
      $('board-phase').value=t.progress?.phase||'editing';
    }
  });
  $('board-clear').onclick=()=>open('');
  filter.onchange=drawMail;
  $('board-create').onclick=guard(create);
  $('board-refresh').onclick=()=>refresh(true);
  reset();
  setInterval(()=>{
    if(!state.info||state.busy||document.hidden||$('dialog').open||state.view!=='board')return;
    void refresh();
  },5000);
  return {open,refresh,reset,summary};
}

