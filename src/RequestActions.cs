sealed partial class Store
{
    record NextAction(long Id,string From,string To,string Path,string Action,string Reason,int Remaining=0);

    NextAction NextStep(Settings state,WorkRequest request,string from,string to,EditHint hint,Snapshot head)
    {
        NextAction Step(string action,string reason)=>new(request.Id,from,to,request.Path,action,reason);
        if(hint.Action is "unknown" or "blocked")
            return Step("check",hint.Reason);
        if(!hint.Participants.Contains(to) && hint.Assigned!=to)
            return Step("check",Lang.Text("수신 작업의 담당 범위가 바뀌었습니다.","Receiving task scope changed."));
        if(hint.Owner==to && hint.Action=="prepare") return Step("prepare",hint.Reason);
        if(hint.Owner==to && hint.Action=="request-key")
        {
            if(state.AtomicKeys.TryGetValue(request.Path,out var key) && key.Expires>DateTimeOffset.UtcNow)
                return Step("check",Lang.Text("이미 발급한 키의 사용·만료 여부를 확인하세요.","Check whether the existing key was used or expired."));
            return Step("allow",hint.Reason);
        }
        if(hint.Action=="shared" && hint.Scope=="included" && hint.Participants.Contains(to) &&
            (hint.Assigned==null || hint.Assigned==to))
        {
            try
            {
                if(!ChangesFor(head,request.Path).ContainsKey(request.Path))
                    return Step("fix",Lang.Text("아직 변경이 없어 인계할 수 없습니다. 담당자에게 수정을 요청하세요.","No changes to hand off yet. Ask the owner to edit."));
                var others=hint.Participants.Where(n=>n!=from && n!=to).ToArray();
                return Step("handoff",others.Length==0?Lang.Text("공유 파일 변경 · 인계 범위를 검토하세요.","Shared file changed · Review the handoff scope"):
                    Lang.Text("추가로 범위에서 빠지는 작업 · ","Other tasks losing scope · ")+string.Join(", ",others)+Lang.Text(" · 합의 후 --accept-others 필요"," · Agree first, then use --accept-others"));
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                return Step("check",Lang.Text("변경 조회 실패 · 인계 보류","Lookup failed · Handoff paused"));
            }
        }
        return Step("fix",Lang.Text("담당자가 직접 수정하거나 인계 범위를 협의하세요. ","Ask the owner to edit or agree on the handoff scope. ")+hint.Reason);
    }

    // Simulate closing one request, not every edge between the same two tasks.
    static int RemainingCycles(WorkRequest[] requests,long skip)
    {
        var edges=requests.Where(r=>r.Id!=skip).ToLookup(r=>r.From,r=>r.To);
        int count=0;
        foreach(var node in edges)
        {
            var todo=new Stack<Guid>(node);
            HashSet<Guid> seen=[];
            while(todo.TryPop(out var next))
            {
                if(next==node.Key) {count++; break;}
                if(seen.Add(next)) foreach(var child in edges[next]) todo.Push(child);
            }
        }
        return count;
    }

    NextAction[] Suggest(Settings state,Dictionary<string,Options> scopes,long[] ids)
    {
        var names=Participants(state);
        var wanted=ids.ToHashSet();
        var requests=state.Requests.Where(r=>wanted.Contains(r.Id)).ToArray();
        try
        {
            var head=At(Head());
            var rules=new IgnoreRules(Root);
            return requests.Select(r=>{
                string from=names[r.From],to=names[r.To];
                var hint=Advise(state,scopes,r.Path,from,head,rules);
                var step=NextStep(state,r,from,to,hint,head);
                return step with {Remaining=RemainingCycles(requests,r.Id)};
            }).OrderBy(s=>s.Action=="check").ThenBy(s=>s.Remaining)
                .ThenBy(s=>s.Action switch {"prepare"=>0,"fix"=>1,"allow"=>2,_=>3}).ThenBy(s=>s.Id).ToArray();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            return requests.Select(r=>new NextAction(r.Id,names[r.From],names[r.To],r.Path,"check",
                Lang.Text("조회 실패로 추천 보류","Lookup failed. No recommendation available."),RemainingCycles(requests,r.Id))).ToArray();
        }
    }

    // Resolve the live ticket under the same gate used by cancel and reply.
    // The existing handoff/key writer persists the event and the operation in one save.
    public object ResolveRequest(long id,string[] args,string? version=null)
    {
        bool preview=args is ["handoff"];
        using var gate=Gate(args.Length==0 || preview);
        var state=Load();
        if(version!=null && version!=pendingStore.Version()) throw new CliConflict(Lang.Text("현황판을 새로고침하세요.","Refresh the board."));
        int index=state.Requests.FindIndex(r=>r.Id==id && r.Open);
        if(index<0) throw new CliConflict(Lang.Text("진행 중인 요청 번호를 확인하세요.","Check the open request number."));
        var ticket=state.Requests[index];
        var names=Participants(state);
        if(!names.TryGetValue(ticket.From,out var from) || !names.TryGetValue(ticket.To,out var to))
            throw new CliConflict(Lang.Text("참여 작업이 종료되었습니다.","A participating task has ended."));
        var head=At(Head());
        var path=Relative(ticket.Path);
        var hint=Advise(state,ActiveScopes(state),path,from,head,new IgnoreRules(Root));
        var step=NextStep(state,ticket,from,to,hint,head);
        // Only this ticket, its participants and this path bind the approval.
        // Handoff additionally fingerprints the live selection and review state in Handoff().
        var participants=hint.Participants.Append(from).Append(to).Distinct().Order(StringComparer.Ordinal)
            .Select(name=>{
                var task=state.Tasks[name];
                return new {name,task.Started,task.CheckoutThread,policy=task.Policy(path)};
            }).ToArray();
        var otherTasks=hint.Participants.Where(n=>n!=from && n!=to).ToArray();
        var stamp=HashText(System.Text.Json.JsonSerializer.Serialize(new {
            Root,ticket,from,to,index=git.Index(path),participants,hint.Assigned,hint.Scope,hint.Owner,active=hint.Participants,step.Action,
            revision=head.Files.GetValueOrDefault(path)?.Revision,
            file=step.Action=="allow"?Inspect(path).Hash:null
        },Json));
        if(args.Length==0) return new {step,hint,otherTasks,fingerprint=stamp,canAct=state.Tasks[to].CheckoutThread==CheckoutThread};
        if(state.Tasks[to].CheckoutThread!=CheckoutThread) throw new CliConflict(Lang.Text("요청을 받은 담당 대화에서 실행하세요.","Run in the session that received the request."));
        if(preview)
        {
            if(step.Action!="handoff") throw new CliConflict(step.Reason);
            return Handoff(from,["--dry-run","--",path],head,state,stamp,ticket,otherTasks);
        }
        bool allow=args is ["allow","--fingerprint",_];
        bool acceptOthers=args is ["handoff","--fingerprint",_,..,"--accept-others"];
        if(acceptOthers) args=args[..^1];
        if(!allow && args is not (["handoff","--fingerprint",_] or ["handoff","--fingerprint",_,"--accept-existing"]))
            throw new ArgumentException("task resolve ID | task resolve ID handoff | task resolve ID allow|handoff --fingerprint HASH");
        if(step.Action!=args[0] || allow && args[2]!=stamp)
            throw new CliConflict(Lang.Text("요청 상태나 담당 조건이 바뀌었습니다. task resolve로 다시 확인하세요.","Request status or ownership changed. Run task resolve again."));
        if(!allow && otherTasks.Length>0 && !acceptOthers) throw new CliConflict(step.Reason);
        var now=DateTimeOffset.UtcNow;
        var status=allow?"allow":"done";
        var history=ticket.History??[new(ticket.Status,ticket.Updated,ticket.Note,null)];
        history.Add(new(status,now,allow?Lang.Text("일회용 키 발급 · 적용 후 완료 확인","One-time key issued · Confirm completion after applying"):(Lang.English ? $"Handoff complete · {to} → {from}" : $"인계 완료 · {to} → {from}"),false));
        state.Requests[index]=ticket with {History=history,Status=status,Updated=now};
        if(allow) return AtomicPermissionLocked("allow",to,path,null,state,state.Requests[index]);
        return Handoff(from,[..args[1..],"--",path],head,state,stamp,state.Requests[index],otherTasks);
    }
}

