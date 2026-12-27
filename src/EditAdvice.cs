sealed partial class Store
{
    static string ScopeKind(Options scope,WorkTask task,string path)
    {
        if(scope.Excludes(path)) return "excluded";
        if(task.Released(path)) return "rejoin";
        return scope.Contains(path)?"included":"new";
    }

    record EditHint(string Path,string Scope,string? Assigned,string[] Participants,string? Owner,
        string? Policy,string Action,string Reason)
    {
        public string? EditOwner=>Owner;
    }

    string? EditOwner(Settings state,Dictionary<string,Options> scopes,string path)
    {
        try { return CheckoutOwner(state,path,scopes); }
        catch(CliConflict) { return null; } // No single owner for overlapping scopes.
    }

    // Guidance only. The editing commands always check the live file and policy again.
    EditHint Advise(Settings state,Dictionary<string,Options> scopes,string path,string? actor,
        Snapshot head,IgnoreRules rules)
    {
        var assigned=state.Assigned.GetValueOrDefault(path);
        var participants=scopes.Keys.Where(n=>ScopeKind(scopes[n],state.Tasks[n],path)=="included")
            .Order(StringComparer.Ordinal).ToArray();
        string scope=actor==null?"unknown":ScopeKind(scopes[actor],state.Tasks[actor],path);
        string? owner=null,policy=null;
        EditHint Hint(string action,string reason)=>new(path,scope,assigned,participants,owner,policy,action,reason);
        if(scope=="excluded") return Hint("blocked",Lang.Text("작업에서 제외된 경로","Excluded from task"));
        try
        {
            var baseline=head.Files.GetValueOrDefault(path);
            if(!rules.Includes(path,baseline!=null)) return Hint("blocked",Lang.Text("추적 제외 경로","Ignored path"));
            RequireEditable(path);
            var entry=Lookup(path,true,true);
            if(entry==null && Lookup(path,false,true)!=null) return Hint("blocked",Lang.Text("경로 대소문자 확인 필요","Check path capitalization"));
            if(entry is DirectoryInfo || entry is FileInfo {IsReadOnly:true}) return Hint("blocked",Lang.Text("폴더 또는 읽기 전용 파일","Folder or read-only file"));
            if(participants.Length>1) return Hint("shared",Lang.Text("여러 작업이 겹칩니다. 담당 범위를 먼저 정리하세요.","Multiple tasks overlap. Resolve ownership first."));
            if(scope=="rejoin")
            {
                owner=assigned??participants.FirstOrDefault();
                if((owner!=null && owner!=actor) || participants.Any(n=>n!=actor))
                    return Hint("contact",Lang.Text("다른 담당 작업과 먼저 협의하세요. 재편입하면 범위가 다시 겹칠 수 있습니다.","Coordinate with the other owner first. Rejoining may cause overlap."));
                return Hint("extend",Lang.Text("인계 후 재편입 검토","Review rejoining after handoff"));
            }
            owner=CheckoutOwner(state,path,scopes);
            if(owner!=null)
            {
                if(!state.Tasks.TryGetValue(owner,out var task) || task.Released(path))
                    return Hint("blocked",Lang.Text("배정과 활성 범위를 확인하세요.","Check assignments and active scope."));
                policy=task.Policy(path);
            }
            if(owner==null) return Hint(actor==null?"begin":"extend",entry==null && baseline==null?Lang.Text("신규 파일","New file"):Lang.Text("담당 작업 없음","No owner"));
            if(policy=="allow-atomic")
            {
                if(entry==null) return Hint("blocked",Lang.Text("공유 원본이 없습니다. 삭제 여부를 확인하세요.","Shared source missing. Check whether it was deleted."));
                if(!CheckoutPolicy.ExplicitText(path) || baseline?.Size>ThreeWayMerge.AtomicTextLimit)
                    return Hint("blocked",Lang.Text("공유 텍스트 준비 제한","Cannot prepare this shared text"));
                using var input=File.Open(entry.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                ThreeWayMerge.AtomicText(input);
                return Hint("prepare",Lang.Text("optimistic prepare 사용","Use optimistic prepare"));
            }
            if(owner==actor) return scope!="included"?Hint("extend",Lang.Text("배정된 파일을 활성 범위에 추가","Add assigned file to active scope")):
                state.Tasks[owner].CheckoutThread!=CheckoutThread?Hint("contact",Lang.Text("담당 대화에서 진행","Continue in the owning session")):
                Hint("edit",Lang.Text("현재 작업 담당 · 기존 편집 절차 사용","Owned by this task · Use the existing edit workflow"));
            if(policy=="exclusive" || entry==null) return Hint("contact",Lang.Text("담당자 수정 또는 인계 협의","Ask the owner to edit or arrange a handoff"));
            if(policy=="key-required") return Hint("request-key",Lang.Text("담당자에게 일회용 허용 요청","Request one-time permission from the owner"));
            return Hint("blocked",Lang.Text("편집 정책 확인 필요","Check edit policy"));
        }
        catch(CliConflict e) {return Hint("blocked",e.Message);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            return Hint("unknown",Lang.Text("파일 조회 실패 · ","File lookup failed · ")+e.Message);
        }
    }

    object FileAdvice(Settings state,string revision,string[] paths,Options opts)
    {
        if(opts.ForTask!=null && !state.Tasks.ContainsKey(opts.ForTask))
            throw new CliConflict(Lang.Text("활성 작업 이름을 확인하세요.","Check the active task name."));
        var scopes=ActiveScopes(state);
        var head=At(revision);
        var rules=new IgnoreRules(Root);
        var files=paths.Take(opts.Limit??paths.Length)
            .Select(path=>Advise(state,scopes,path,opts.ForTask,head,rules)).ToArray();
        return new {head=revision,total=paths.Length,truncated=files.Length<paths.Length,
            counts=files.GroupBy(f=>f.Action).ToDictionary(g=>g.Key,g=>g.Count()),files};
    }
}

