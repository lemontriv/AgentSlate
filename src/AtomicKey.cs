using System.Security.Cryptography;

record AtomicNotice(string Before,string After,string Via,string? Actor,int Count,string? Ranges=null,string? AuthorTask=null);
record AtomicKey(string Owner,string Baseline,string Digest,DateTimeOffset Expires,string GitState);

sealed partial class Store
{
    // A local routing guard against accidental self-approval, not an OS identity.
    static string? CheckoutThread=>ResolveSession();
    internal static void ValidateSession()=>_=CheckoutThread;

    static string? ResolveSession()
    {
        var session=Environment.GetEnvironmentVariable("SLATE_SESSION_ID");
        if(session!=null)
        {
            if(!Guid.TryParseExact(session,"D",out var id) || id==Guid.Empty)
                throw new ArgumentException("SLATE_SESSION_ID must be a non-zero UUID (xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx).");
            // Keep explicit sessions distinct even when the UUID matches a Codex thread.
            return HashText("slate:"+id.ToString("N"));
        }
        return Guid.TryParse(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"),out var thread)
            ? HashText(thread.ToString("N")) : null;
    }

    static string ReadAtomicKey()
    {
        if(!Console.IsInputRedirected || Console.ReadLine() is not {Length:32} key || !key.All(Uri.IsHexDigit))
            throw new ArgumentException(Lang.Text("표준 입력으로 일회용 키 하나를 전달하세요.","Pass one one-time key via standard input."));
        return HashText(key);
    }

    string? CheckoutOwner(Settings state,string path,Dictionary<string,Options>? scopes=null)
    {
        string? owner=state.Assigned.GetValueOrDefault(path);
        foreach(var (name,scope) in scopes??ActiveScopes(state))
        {
            if(state.Tasks[name].Released(path)) continue;
            if(!scope.Contains(path) || scope.Excludes(path)) continue;
            if(owner!=null && owner!=name) throw new CliConflict(Lang.Text("여러 작업이 겹칩니다. 담당 범위를 먼저 정리하세요: ","Multiple tasks overlap. Resolve ownership first: ")+path);
            owner=name;
        }
        return owner;
    }

    public object AtomicPermission(string action,string name,string input,string? mode=null)
    {
        var path=Relative(input);
        using var gate=Gate();
        var state=Load();
        return AtomicPermissionLocked(action,name,path,mode,state);
    }

    object AtomicPermissionLocked(string action,string name,string path,string? mode,Settings state,WorkRequest? request=null)
    {
        if(!state.Tasks.TryGetValue(name,out var task) || task.Released(path))
            throw new CliConflict(Lang.Text("담당 작업을 확인하세요: ","Check the assigned task: ")+path);
        if(task.CheckoutThread!=CheckoutThread)
            throw new CliConflict(Lang.Text("담당 작업을 시작한 대화에서 실행하세요. 이전 작업은 담당자가 task begin으로 재개하세요.","Use the session that started the task. For older tasks, the owner must resume with task begin."));
        if(action=="revoke")
        {
            if(!state.AtomicKeys.TryGetValue(path,out var prior) || prior.Owner!=name)
                throw new CliConflict(Lang.Text("취소할 키가 없습니다.","No key to revoke."));
            state.AtomicKeys.Remove(path);
            pendingStore.Save(state);
            return new {revoked=true};
        }
        AtomicFile(path);
        if(CheckoutOwner(state,path)!=name)
            throw new CliConflict(Lang.Text("단독 담당 작업만 허용할 수 있습니다: ","Only tasks with sole ownership can grant access: ")+path);
        if(action=="policy")
        {
            if(mode==null || !CheckoutPolicy.Supported(mode))
                throw new ArgumentException("allow-optimistic | exclusive | key-required");
            if(mode=="allow-atomic") CheckoutPolicy.RequireShareable(path);
            var policies=new Dictionary<string,string>(task.AtomicPolicies??[]) {[path]=mode};
            state.Tasks[name]=task with {AtomicPolicies=policies};
            state.AtomicKeys.Remove(path);
            pendingStore.Save(state);
            return new {path,policy=mode};
        }
        if(task.Policy(path)!="key-required") throw new CliConflict(Lang.Text("현재 정책: ","Current policy: ")+task.Policy(path));
        var now=DateTimeOffset.UtcNow;
        foreach(var expired in state.AtomicKeys.Where(p=>p.Value.Expires<=now).Select(p=>p.Key).ToArray())
            state.AtomicKeys.Remove(expired);
        var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var expires=now.AddMinutes(15);
        state.AtomicKeys[path]=new(name,task.Baseline,HashText(key),expires,HashText(git.FileState(path)));
        pendingStore.Save(state);
        if(request!=null) return new {key,expires,requestId=request.Id,status=request.Status,open=request.Open,waiting=request.Wait};
        return new {key,expires};
    }

    // Under Gate: revalidate on every merge attempt, even if the file is now unassigned.
    string AtomicTarget(string path,string? digest,out Settings state,out string? owner)
    {
        var target=AtomicFile(path);
        state=Load();
        owner=CheckoutOwner(state,path);
        var policy=owner!=null && state.Tasks.TryGetValue(owner,out var active) && !active.Released(path)
            ?active.Policy(path):"exclusive";
        if(owner!=null && policy=="exclusive") throw new CliConflict(Lang.Text("독점 작업: ","Exclusive task: ")+owner);
        if(digest==null)
        {
            if(owner!=null && policy!="allow-atomic") throw new CliConflict((Lang.English ? $"Request a one-time key from task {owner}: {path}" : $"담당 작업 {owner}에 일회용 키를 요청하세요: {path}"));
        }
        else if(policy!="key-required" || owner==null || !state.AtomicKeys.TryGetValue(path,out var grant) ||
            grant.Owner!=owner || grant.Digest!=digest || grant.Expires<=DateTimeOffset.UtcNow ||
            !state.Tasks.TryGetValue(owner,out var task) || task.Released(path) || task.Baseline!=grant.Baseline ||
            grant.GitState!=HashText(git.FileState(path)))
            throw new CliConflict(Lang.Text("일회용 키, 담당 작업 또는 Git 상태를 확인하세요: ","Invalid key, changed owner or changed Git state: ")+path);
        return target;
    }
}

