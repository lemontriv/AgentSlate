record TaskProgress(string Phase,string Purpose,DateTimeOffset Reported,bool ByUser=false);
record BuildReport(string State,string? Reason,DateTimeOffset Reported,bool ByUser);
record RequestEvent(string Status,DateTimeOffset Time,string? Note,bool? ByUser);
record WorkRequest(long Id,Guid From,Guid To,string Sender,string Recipient,
    string Path,string Message,bool Wait,DateTimeOffset Updated,string Status="open",string? Note=null,
    List<RequestEvent>? History=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Open=>Status is not ("reject" or "cancel" or "done");
}

sealed partial class Store
{
    // Allocate on first request. Renames and extensions retain the ID, re-adopting a baseline does not.
    static Dictionary<Guid,string> Participants(Settings state)=>state.Tasks
        .Where(p=>p.Value.CoordinationId.HasValue).ToDictionary(p=>p.Value.CoordinationId!.Value,p=>p.Key);

    static object MailCounts(Settings state,WorkTask task)
    {
        var active=Participants(state);
        return new {
            incoming=state.Requests.Count(r=>r.Open && r.To==task.CoordinationId && active.ContainsKey(r.From)),
            waiting=state.Requests.Count(r=>r.Open && r.Wait && r.From==task.CoordinationId && active.ContainsKey(r.To))
        };
    }

    static string RequestText(string value)
    {
        value=value.Trim();
        if(value.Length is 0 or >500 || value.Any(char.IsControl))
            throw new ArgumentException(Lang.Text("한 줄로 1~500자를 입력하세요.","Enter 1–500 characters on a single line."));
        return value;
    }

    static IEnumerable<object> Mail(Settings state,Guid? actor=null,bool includeClosed=false)
    {
        var names=Participants(state);
        foreach(var r in state.Requests.OrderByDescending(r=>r.Updated))
        {
            if(actor!=null && actor!=r.From && actor!=r.To) continue;
            var from=names.GetValueOrDefault(r.From);
            var to=names.GetValueOrDefault(r.To);
            bool open=r.Open && from!=null && to!=null;
            if(actor==null && !open && !includeClosed) continue;
            yield return new {r.Id,from=from??r.Sender,to=to??r.Recipient,r.Path,r.Message,r.Note,
                status=r.Open && !open?"expired":r.Status,waiting=open && r.Wait,r.Updated,
                open,r.History,canReply=open && state.Tasks[to!].CheckoutThread==CheckoutThread};
        }
    }

    // Only the local window can submit an explicitly confirmed user action.
    object BoardAction(Request input)
    {
        string name=input.Name??throw new ArgumentException(Lang.Text("작업을 선택하세요.","Select a task."));
        string[] args=input.Paths??[];
        if(input.Fingerprint==null || input.Id is not ("request" or "progress" or "reply" or "cancel" or "build") ||
            args.Any(a=>a==null)) throw new ArgumentException(Lang.Text("현황판을 다시 확인하세요.","Check the board again."));
        return Coordinate(input.Id,name,args,input.Fingerprint,input.Direct);
    }

    public object Coordinate(string action,string name,string[] args)=>Coordinate(action,name,args,null,false);

    object Coordinate(string action,string name,string[] args,string? version,bool direct)
    {
        using var gate=Gate(action=="inbox");
        var state=Load();
        if(!state.Tasks.TryGetValue(name,out var task)) throw new CliConflict(Lang.Text("활성 작업 이름을 확인하세요.","Check the active task name."));
        if(action=="inbox" && args.Length==0)
            return new {name,mail=MailCounts(state,task),requests=Mail(state,task.CoordinationId??Guid.Empty).ToArray()};
        if(version!=null && version!=pendingStore.Version())
            throw new CliConflict(Lang.Text("작업 정보가 바뀌었습니다. 창을 닫고 현황판을 새로고침하세요.","Task details changed. Close this window and refresh the board."));
        bool byUser=version!=null && CheckoutThread==null;
        if(task.CheckoutThread!=CheckoutThread && !(byUser && direct))
            throw new CliConflict(Lang.Text("담당 대화에서 실행하거나 일반 창에서 사용자 직접 처리를 확인하세요.","Run in the owning session or confirm manual handling in a regular window."));
        var now=DateTimeOffset.UtcNow;
        if(action=="build")
        {
            // Check and reserve under the same pending-store gate. Never hold it across a build.
            if(CheckoutThread==null && !(byUser && direct && args is ["clear" or "finish"]))
                throw new CliConflict(Lang.Text("고유 세션 ID를 설정하세요.","Set a unique session ID."));
            var current=task.Build?.State;
            BuildReport report;
            if(args is ["start"] or ["hold",_])
            {
                var blockers=state.Tasks.Where(p=>p.Value.Build?.State=="running" ||
                    (args[0]=="start" && p.Value.Build?.State=="hold")).Select(p=>p.Key).ToArray();
                if(blockers.Length>0)
                    throw new CliConflict(Lang.Text("빌드 조율 중입니다. task board 확인: ","Check task board for build blockers: ")+string.Join(", ",blockers));
                report=args[0]=="start"?new("running",null,now,byUser):new("hold",RequestText(args[1]),now,byUser);
            }
            else if((args is ["clear"] && current=="hold") || (args is ["finish"] && current=="running"))
                report=new("clear",null,now,byUser);
            else throw new ArgumentException("task build NAME hold REASON | clear | start | finish");
            state.Tasks[name]=task with {Updated=now,Build=report};
            pendingStore.Save(state);
            return new {name,build=report};
        }
        if(action=="progress" && args is ["editing" or "verifying" or "verified" or "ready" or "blocked",var purpose])
        {
            var progress=new TaskProgress(args[0],RequestText(purpose),now,byUser);
            state.Tasks[name]=task with {Updated=now,Progress=progress};
            pendingStore.Save(state);
            return new {name,progress};
        }
        WorkRequest request;
        if(action=="request" && (args.Length==3 || args is [_,_,_,"--wait"]))
        {
            string target=args[0],path=Relative(args[1]);
            if(target==name || !state.Tasks.TryGetValue(target,out var other))
                throw new CliConflict(Lang.Text("다른 활성 작업을 지정하세요.","Specify another active task."));
            var scope=ActiveScopes(state)[target];
            if(other.Released(path) ||
                state.Assigned.GetValueOrDefault(path)!=target && (!scope.Contains(path) || scope.Excludes(path)))
                throw new CliConflict(Lang.Text("수신 작업의 담당 범위를 확인하세요.","Check the receiving task's scope."));
            if(state.Requests.Any(r=>r.Open && r.From==task.CoordinationId && r.To==other.CoordinationId && r.Path==path))
                throw new CliConflict(Lang.Text("같은 파일의 진행 중인 요청이 있습니다.","There is an open request for this file."));
            long next=checked((state.Requests.LastOrDefault()?.Id??0)+1);
            var from=task.CoordinationId??Guid.NewGuid();
            var to=other.CoordinationId??Guid.NewGuid();
            task=task with {CoordinationId=from};
            state.Tasks[target]=other with {CoordinationId=to};
            request=new(next,from,to,name,target,path,RequestText(args[2]),args.Length==4,now,History:[new("open",now,null,byUser)]);
            state.Requests.Add(request);
        }
        else if((action=="cancel" && args.Length==1 || action=="reply" && args.Length is 2 or 3 &&
            args[1] is "fix" or "allow" or "handoff" or "hold" or "reject" or "done") && long.TryParse(args[0],out long id))
        {
            int index=state.Requests.FindIndex(r=>r.Id==id);
            if(index<0) throw new CliConflict(Lang.Text("요청 번호를 확인하세요.","Check the request number."));
            var prior=state.Requests[index];
            if(!prior.Open || (action=="cancel"?prior.From:prior.To)!=task.CoordinationId ||
                !state.Tasks.Values.Any(t=>t.CoordinationId==(action=="cancel"?prior.To:prior.From)))
                throw new CliConflict(Lang.Text("종료된 요청이거나 담당 작업이 다릅니다.","Request closed or owner changed."));
            var status=action=="cancel"?"cancel":args[1];
            var note=args.Length==3?RequestText(args[2]):null;
            var history=prior.History??[new(prior.Status,prior.Updated,prior.Note,null)];
            history.Add(new(status,now,note,byUser));
            request=prior with {Status=status,Updated=now,Note=note??prior.Note,History=history};
            state.Requests[index]=request;
        }
        else throw new ArgumentException("task --help");
        state.Tasks[name]=task with {Updated=now};
        pendingStore.Save(state);
        return new {request.Id,request.Status,request.Path,request.Updated,waiting=request.Open && request.Wait};
    }

    public object Board()=>Board(null,false);

    object Board(string? knownVersion,bool gui,bool summary=false,long? cycle=null,string? focusPath=null)
    {
        using var gate=Gate(true);
        string? version=gui?pendingStore.Version():null;
        if(cycle!=null && knownVersion!=version) throw new CliConflict(Lang.Text("현황판을 새로고침하세요.","Refresh the board."));
        if(gui && cycle==null && knownVersion==version) return new {unchanged=true};
        var state=Load();
        var names=Participants(state);
        var waits=state.Requests.Where(r=>r.Open && r.Wait && names.ContainsKey(r.From) && names.ContainsKey(r.To))
            .Select(r=>new {r.Id,from=names[r.From],to=names[r.To],r.Path,r.Message}).ToArray();
        var edges=waits.ToLookup(w=>w.from,w=>w.to);
        // Mutual reachability groups each cycle once and excludes tasks merely waiting on it.
        HashSet<string> Reach(string start)
        {
            HashSet<string> seen=[];
            Stack<string> todo=new(edges[start]);
            while(todo.TryPop(out var item))
                if(seen.Add(item)) foreach(var next in edges[item]) todo.Push(next);
            return seen;
        }
        var reach=edges.ToDictionary(g=>g.Key,g=>Reach(g.Key));
        List<object> cycles=[];
        HashSet<string> grouped=[];
        var scopes=summary?null:ActiveScopes(state);
        foreach(var (name,targets) in reach)
        {
            if(grouped.Contains(name) || !targets.Contains(name)) continue;
            var members=targets.Where(t=>reach.TryGetValue(t,out var back) && back.Contains(name)).ToHashSet();
            grouped.UnionWith(members);
            var requests=waits.Where(w=>members.Contains(w.from) && members.Contains(w.to)).Select(w=>w.Id).ToArray();
            if(cycle!=null && requests.Contains(cycle.Value)) return Suggest(state,scopes!,requests);
            cycles.Add(new {members,requests,
                advice=Lang.Text("해결 후보에서 요청별 처리 방법과 남는 순환을 확인하세요.","Check the proposed actions for each request and the remaining cycles."),
                suggestions=gui || summary?null:Suggest(state,scopes!,requests)});
        }
        if(cycle!=null) throw new CliConflict(Lang.Text("이미 해소된 순환입니다.","This cycle has already been resolved."));
        if(summary) return new {version,count=state.Tasks.Count,cycles=cycles.Count};
        var activeScopes=scopes!;
        var paths=state.Assigned.Keys.Concat(activeScopes.Values.SelectMany(s=>s.Paths))
            .Concat(state.Tasks.Values.SelectMany(t=>t.Owners.Keys))
            .Concat(state.Requests.Where(r=>r.Open).Select(r=>r.Path)).ToHashSet();
        if(activeScopes.Values.Any(s=>s.Roots.Count>0)) paths.UnionWith(At(Head()).Files.Keys);
        // A newly added file under a task folder may not be tracked or assigned yet.
        if(!string.IsNullOrEmpty(focusPath)) paths.Add(focusPath);
        var files=state.Tasks.Keys.ToDictionary(name=>name,_=>new List<string>());
        var shared=new Dictionary<string,string[]>();
        var explicitPaths=activeScopes.ToDictionary(p=>p.Key,p=>p.Value.Paths.ToHashSet());
        foreach(var path in paths.Order(StringComparer.Ordinal))
        {
            var members=new List<string>();
            foreach(var (name,scope) in activeScopes)
            {
                var task=state.Tasks[name];
                if(task.Released(path)) continue;
                if(state.Assigned.GetValueOrDefault(path)!=name && (scope.Excludes(path) ||
                    !explicitPaths[name].Contains(path) && (scope.Roots.Count==0 || !scope.Contains(path)))) continue;
                files[name].Add(path);
                members.Add(name);
            }
            if(members.Count>1) shared.Add(path,members.ToArray());
        }
        var tasks=state.Tasks.Select(p=>new {name=p.Key,p.Value.Updated,p.Value.Progress,p.Value.Build,
            managed=p.Value.CheckoutThread!=null,canAct=p.Value.CheckoutThread==CheckoutThread,
            assigned=state.Assigned.Where(a=>a.Value==p.Key).Select(a=>a.Key),
            scope=files[p.Key],folders=activeScopes[p.Key].Roots,excluded=activeScopes[p.Key].Excluded,
            shared=files[p.Key].Where(shared.ContainsKey),deadlock=grouped.Contains(p.Key),
            waiting=waits.Where(w=>w.from==p.Key)});
        bool canBuild=!state.Tasks.Values.Any(t=>t.Build?.State is "hold" or "running");
        return new {tasks,canBuild,shared,cycles,requests=Mail(state,includeClosed:gui),version,userWindow=gui && CheckoutThread==null};
    }
}

