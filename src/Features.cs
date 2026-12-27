using System.Text;

sealed partial class Store
{
    void ChangeGroup(Settings state,string oldName,string name)
    {
        if(!state.Groups.Remove(oldName)) throw new IOException(Lang.Text("CL을 찾지 못했습니다.","CL not found."));
        if(name!="" && state.Groups.Contains(name)) throw new IOException(Lang.Text("CL 이름 중복","Duplicate CL name"));
        if(state.Tasks.Remove(oldName,out var task) && name!="") state.Tasks.Add(name,task);
        if(name!="") state.Groups.Add(name);
        foreach(var key in state.AtomicKeys.Where(x=>x.Value.Owner==oldName).Select(x=>x.Key).ToArray())
            state.AtomicKeys.Remove(key);
        foreach(var path in state.Assigned.Where(x=>x.Value==oldName).Select(x=>x.Key).ToArray())
            if(name=="") state.Assigned.Remove(path); else state.Assigned[path]=name;
    }

    public object DeleteEmptyGroup(string name)=>ChangePending("editGroup",new(OldName:name,Name:""),ifEmpty:true);

    object ChangePending(string command,Request p,string? expectedHead=null,string? expectedCl=null,bool create=false,bool ifEmpty=false)
    {
        using var gate=Gate();
        var state=Load();
        var before=ClImage.From(state);
        string name=p.Name?.Trim()??"";
        if(name.Length>80 || name.Any(char.IsControl)) throw new IOException(Lang.Text("잘못된 CL 이름","Invalid CL name"));
        switch(command)
        {
            case "newGroup":
                if(name=="" || state.Groups.Contains(name)) throw new IOException(Lang.Text("CL 이름을 확인하세요.","Check the CL name."));
                state.Groups.Add(name); break;
            case "editGroup":
                if(ifEmpty && state.Assigned.Values.Any(group=>group==p.OldName))
                    throw new CliConflict(Lang.Text("배정된 경로가 있어 CL을 삭제하지 않았습니다. cl show NAME으로 확인하세요.","CL still has assigned paths. Run cl show NAME before deleting it."));
                if(p.OldName==null) throw new ArgumentException("CL");
                if(name=="" && state.Tasks.ContainsKey(p.OldName)) throw new CliConflict("task close NAME --expected-head HEAD");
                ChangeGroup(state,p.OldName,name);
                break;
            case "claim":
            case "group":
                if(command=="claim" && name=="") throw new IOException(Lang.Text("대상 CL을 지정하세요.","Specify the destination CL."));
                if(name!="" && !state.Groups.Contains(name))
                {
                    if(!create || command!="claim") throw new IOException(Lang.Text("CL을 찾지 못했습니다.","CL not found."));
                    var existing=state.Groups.FirstOrDefault(g=>string.Equals(g,name,StringComparison.OrdinalIgnoreCase));
                    if(existing!=null) throw new CliConflict((Lang.English ? $"Use the existing CL name exactly: {existing}" : $"기존 CL 이름을 그대로 사용하세요: {existing}"));
                    // The new group and all assignments are persisted together after validation.
                    state.Groups.Add(name);
                }
                if(p.Paths is not {Length:>0}) throw new IOException(Lang.Text("대상을 선택하세요.","Select a target."));
                var head=At(Head());
                CheckHead(expectedHead,head.Revision);
                var files=p.Paths.Where(input=>!input.EndsWith('/') && !input.EndsWith('\\')).Select(input=>Relative(input)).ToArray();
                if(command=="claim" && files.Length!=p.Paths.Length) throw new IOException(Lang.Text("claim에는 개별 파일만 지정하세요.","Specify individual files only for claim."));
                var pending=ChangesFor(head).Where(p=>!p.Value.Conflict).Select(p=>p.Key).ToHashSet();
                foreach(var input in p.Paths)
                {
                    // UI sends exact files. A trailing slash explicitly opts into folder expansion.
                    var folder=input.EndsWith('/') || input.EndsWith('\\');
                    var path=Relative(input.TrimEnd('/','\\'),folder);
                    var matches=folder ? pending.Where(f=>f.StartsWith(path+"/",StringComparison.Ordinal)).ToArray()
                        : pending.Contains(path) ? new[]{path} : Array.Empty<string>();
                    if(matches.Length==0) throw new IOException(Lang.Text("변경 없음: ","No changes: ")+path);
                    if(expectedCl!=null) CheckGroup(state,matches,expectedCl);
                    foreach(var file in matches)
                    {
                        if(command=="claim" && state.Assigned.TryGetValue(file,out var owner) && owner!=name)
                            throw new CliConflict((Lang.English ? $"Assigned to another CL: {file} ({owner})" : $"다른 CL에 배정된 파일: {file} ({owner})"));
                        if(name=="") state.Assigned.Remove(file); else state.Assigned[file]=name;
                    }
                }
                break;
        }
        if(!before.Matches(state))
        {
            var affected=before.Assigned.Keys.Union(state.Assigned.Keys)
                .Where(k=>before.Assigned.GetValueOrDefault(k)!=state.Assigned.GetValueOrDefault(k)).ToArray();
            string action=command switch {
                "newGroup"=>"create","editGroup"=>name==""?"delete":"rename","claim"=>"claim",_=>"move"};
            RecordEvent(state,"cl "+action,Head(),affected,before:before,detail:p.OldName==null?name:p.OldName+" → "+name);
        }
        Write(prefs,state,true);
        return state.Groups;
    }

    public object History(string? input=null,int limit=30)
    {
        string? path=input==null?null:Relative(input);
        return git.History(path,limit);
    }

    public ConsoleText Patch(bool staged,string[] paths)
    {
        var head=At(Head());
        var targets=ChangesFor(head,paths.Select(p=>Relative(p)).ToArray())
            .Where(p=>p.Value.Code!="??").Select(p=>p.Key).ToArray();
        if(targets.Sum(p=>p.Length+3)>24000) throw new ArgumentException("diff [--staged | --unstaged] FILE...");
        var patch=git.Patch(staged,targets);
        CheckHead(head.Revision,Head());
        return new ConsoleText(patch);
    }

    public object Explain(string input)
    {
        string path=Relative(input);
        var tree=At(Head());
        bool tracked=tree.Files.ContainsKey(path);
        bool ignored=!tracked && git.Ignored(path);
        var rules=new IgnoreRules(Root);
        bool excluded=!rules.Includes(path,out var rule,tracked);
        var entry=git.Status(path).GetValueOrDefault(path);
        var state=ignored || excluded?"excluded":entry?.Conflict==true?"conflict":entry!=null?"changed":tracked?"unchanged":"missing";
        return new {path,tracked,ignored,rule,state,code=entry?.Code,head=tree.Revision};
    }

    object Workspace()
    {
        var tree=At(Head());
        var settings=Load();
        var files=ChangesFor(tree).OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new {
            path=p.Key,code=p.Value.Code,conflicted=p.Value.Conflict,
            group=settings.Assigned.GetValueOrDefault(p.Key,""),
            item=p.Value.Conflict?"conflict":p.Value.Code.Contains('D')?"deleted":tree.Files.ContainsKey(p.Key)?"modified":"added"
        }).ToArray();
        CheckHead(tree.Revision,Head());
        return new {head=tree.Revision,branch=git.Branch(),files,settings.Groups};
    }

    object Compare(string input,string? side)
    {
        var path=Relative(input);
        var head=At(Head());
        if(!new IgnoreRules(Root).Includes(path,head.Files.ContainsKey(path)) || git.Ignored(path))
            throw new ExcludedPathException(path);
        var entry=Lookup(path,true,true);
        if(side is "index" or "worktree" && git.Status(path).GetValueOrDefault(path)?.Code!="??")
            return new {text=git.Patch(side=="index",[path])};
        var file=entry is FileInfo?Inspect(path):new Selection(path,null,0);
        var diff=Describe(file,head.Files.GetValueOrDefault(path),new Options("diff",[]),null);
        return new {binary=diff.Kind=="binary",notice=diff.Notice,text=diff.Patch??diff.Notice??""};
    }

    public object Execute(string command,Request p)
    {
        switch(command)
        {
            case "info":return new {info=new {root=Root},recent=Program.Recent()};
            case "status":return Workspace();
            case "history":return History(p.Path);
            case "diff":return Compare(p.Path!,p.Id);
            case "taskBoard":return Board(p.Fingerprint,true,focusPath:p.Path);
            case "requestAdvice":return ResolveRequest(long.Parse(p.Id!),[],p.Fingerprint);
            case "cycleAdvice":return Board(p.Fingerprint,true,cycle:long.Parse(p.Id!));
            case "boardSummary":return Board(p.Fingerprint,true,true);
            case "boardAction":return BoardAction(p);
            case "taskReply":return Coordinate("reply",p.Name!,[p.Id!,p.Message!]);
            case "tasks":return Load().Tasks.Select(t=>new {name=t.Key,t.Value.Started,t.Value.Updated});
            case "taskStart":
                var targets=p.Paths??[];
                var scope=targets.Where(t=>t.EndsWith('/')).SelectMany(t=>new[]{"--path",t});
                return TaskCommand("start",p.Name!,["--expected-head",p.Head!,
                    ..scope,"--",..targets.Where(t=>!t.EndsWith('/'))],true);
            case "taskClose":return TaskCommand("close",p.Name!,["--expected-head",p.Head!],true);
            case "taskResume":return TaskCommand("resume",p.Name!,[],true);
            case "taskCheck":return TaskCommand("check",p.Name!,p.Paths is {Length:>0}?["--summary","--",..p.Paths]:[],true);
            case "handoffPreview":case "handoffApply":
                if(p.Paths is not {Length:>0} || string.IsNullOrWhiteSpace(p.Name))
                    throw new ArgumentException(Lang.Text("인계받을 작업과 변경 파일을 선택하세요.","Choose the receiving task and changed files."));
                string[] proof=command=="handoffPreview"?["--dry-run"]:
                    ["--fingerprint",p.Fingerprint??throw new ArgumentException(Lang.Text("인계 미리보기가 필요합니다.","Preview the handoff first."))];
                if(command=="handoffApply" && p.AcceptExisting) proof=[..proof,"--accept-existing"];
                return TaskCommand("handoff",p.Name,[..proof,"--",..p.Paths],true);
            case "taskCheckpoint":return TaskCommand("checkpoint",p.Name!,["--fingerprint",p.Fingerprint!],true);
            case "newGroup":case "editGroup":case "group":return ChangePending(command,p);
            default:throw new IOException(Lang.Text("지원하지 않는 명령: ","Unsupported command: ")+command);
        }
    }
}
record Request(string? Path=null,string[]? Paths=null,string? Name=null,string? OldName=null,
    string? Id=null,string? Head=null,string? Fingerprint=null,string? Message=null,
    bool AcceptExisting=false,bool Direct=false);

