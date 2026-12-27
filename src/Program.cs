using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

record IncompleteStatus(object Output);

static class Lang
{
    public static bool English {get;set;}=string.Equals(Environment.GetEnvironmentVariable("SLATE_LANG"),"en",StringComparison.OrdinalIgnoreCase);
    public static string Text(string ko,string en)=>English?en:ko;
}

static class Program
{
    // Console encoding must not change the persisted JSON or review fingerprints.
    static readonly JsonSerializerOptions ConsoleJson=new(Store.Json) {
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    static string Registry=>Path.Combine(Store.Data,"recent.json");
    public static string[] Recent()=>File.Exists(Registry)?Store.Read<string[]>(Registry):[];
    public static void Remember(Store store)=>Store.Write(Registry,new[]{store.Root}.Concat(Recent())
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray(),true);

    [STAThread]
    static int Main(string[] args)
    {
        bool cli=args.FirstOrDefault()=="--cli";
        bool quiet=false,errorJson=false;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        string? error=null;
        int bytes=0;
        bool truncated=false,reused=false;
        try {
            if(cli)
            {
                Console.OutputEncoding=Encoding.UTF8;
                var arguments=new List<string>();
                for(int i=1;i<args.Length;i++)
                {
                    string arg=args[i];
                    if(arg=="--") { arguments.AddRange(args[i..]); break; }
                    if(arg=="--quiet") { quiet=true; continue; }
                    if(arg=="--error-json") { errorJson=true; continue; }
                    arguments.Add(arg);
                    if(arg is "--project" or "--for-task" or "-m" or "--expected" or "--path" or "--exclude-path" or "--search"
                        or "--files-from" or "--save" or "--since" or "--since-review" or "--cl" or "--key" or "--expected-cl" or "--output" or "--baseline" or "-S")
                        if(i+1<args.Length) arguments.Add(args[++i]);
                }
                Store.ValidateSession();
                var result=Cli(arguments.ToArray());
                bool incomplete=result is IncompleteStatus;
                if(result is IncompleteStatus partial) result=partial.Output;
                bool conflict=result is StrictConflict;
                if(result is StrictConflict blocked) result=blocked.Output;
                error=incomplete?"locked":conflict?"conflict":null;
                truncated=result.GetType().GetProperty("truncated")?.GetValue(result) is true ||
                    result.GetType().GetProperty("next")?.GetValue(result)!=null ||
                    result is ConsoleText page && page.Value.Contains(Lang.Text("[계속] --limit","[More] --limit"));
                reused=result.GetType().GetProperty("reused")?.GetValue(result) is true;
                if(!quiet || conflict || incomplete || result.GetType().GetProperty("warning")?.GetValue(result)!=null)
                {
                    string output=result is ConsoleText text?text.Value:JsonSerializer.Serialize(result,ConsoleJson)+Environment.NewLine;
                    bytes=Encoding.UTF8.GetByteCount(output);
                    Console.Write(output);
                }
                if(errorJson && incomplete) WriteError("locked",Lang.Text("일부 파일이 잠겨 있습니다.","Some files are locked."),true);
                if(errorJson && conflict) WriteError("conflict",Lang.Text("작업 충돌을 확인하세요.","Check task conflicts."),false);
                return incomplete ? 2 : conflict ? 3 : 0;
            }
            else {
                Store.ValidateSession();
                ApplicationConfiguration.Initialize();
                using var maintenance=new System.Threading.Timer(_=>EditCleanup.Sweep(true),
                    null,TimeSpan.Zero,TimeSpan.FromDays(1));
                Application.Run(new Window(args));
            }
            return 0;
        } catch(Exception e) {
            if(cli)
            {
                error=e switch {
                    RecoveryRequired=>"recovery_required", CliConflict=>"conflict", ExcludedPathException=>"excluded",
                    IOException io when (io.HResult & 0xffff) is 32 or 33=>"locked",
                    UnauthorizedAccessException=>"access_denied", FileNotFoundException or DirectoryNotFoundException=>"missing",
                    ArgumentException or FormatException or OverflowException=>"invalid_argument",
                    _=>"failed"
                };
                if(errorJson && e is CliConflict {Details:not null} conflictError)
                    Console.Error.WriteLine(JsonSerializer.Serialize(new {code=error,message=e.Message,retryable=false,details=conflictError.Details},ConsoleJson));
                else if(errorJson) WriteError(error,e.Message,error=="locked");
                else Console.Error.WriteLine(e.Message);
            }
            else MessageBox.Show(e.Message,"AgentSlate");
            return e is RecoveryRequired?5:1;
        } finally {
            if(usageStore!=null) EditCleanup.Sweep();
            usageStore?.RecordUsage(usageCommand,error,timer.ElapsedMilliseconds,bytes,truncated,reused);
        }
    }

    static void WriteError(string code,string message,bool retryable)=>
        Console.Error.WriteLine(JsonSerializer.Serialize(new {code,message,retryable},ConsoleJson));

    const string GuideUsage="guide [edit|build|resolve|finish]";

    static ConsoleText Guide(string[] topics)
    {
        string text=topics switch {
            []=>Lang.Text(
                "고유 SLATE_SESSION_ID 또는 CODEX_THREAD_ID 유지. git status와 AgentSlate status, task board, task find FILE로 기존 변경·배정 확인 및 보존.\n재개는 task resume NAME, 신규는 task begin NAME --expected-head HEAD FILE (고유 이름, 전체 Git 해시 또는 unborn, 상대 경로). Git 작업은 승인 범위만.\n공유 편집 전 guide edit, 빌드가 깨지는 수정이나 빌드 전 guide build, 요청·대기 시 guide resolve, 마감 전 guide finish.",
                "Keep a unique SLATE_SESSION_ID or CODEX_THREAD_ID. Check git status, AgentSlate status, task board and task find FILE. Preserve existing work.\nResume with task resume NAME or start with task begin NAME --expected-head HEAD FILE (unique name, full Git hash or unborn, relative path). Respect Git permissions.\nRead guide edit before shared edits, guide build before breaking changes or builds, guide resolve for requests or waits, and guide finish before wrapping up."),
            ["edit"]=>Lang.Text(
                "공유 파일은 직접 덮어쓰지 마세요. 허용된 텍스트만 edit prepare FILE → prepared 사본 수정 → edit apply FILE --from PREPARED → diff FILE 확인. 거절 시 guide resolve, 충돌 시 사본 보존 후 재검토.",
                "Never overwrite shared files. For permitted text, use edit prepare FILE, edit only the prepared copy, then edit apply FILE --from PREPARED and check diff FILE. If denied, see guide resolve. Keep conflicting copies for review."),
            ["build"]=>Lang.Text(
                "task build NAME 뒤에 다음을 붙입니다.\n불안정한 편집 전 hold \"사유\" 성공 필수. 사유 갱신도 hold. 안정되면 대기 전에 clear.\n빌드 직전 start 성공 시에만 실행. 거절되면 task board 확인 후 재시도. 실패·취소도 실제 종료 후 finally에서 finish.",
                "Append to task build NAME:\nBefore a breaking edit, require hold \"reason\" to succeed. Repeat to update. Once stable, clear before waiting.\nBuild only after start succeeds. If blocked, check task board and retry later. Run finish in finally after exit, even on failure or cancellation."),
            ["resolve"]=>Lang.Text(
                "task request NAME OWNER FILE \"요청\"에 실제로 막힐 때만 --wait 추가. 대기 중에도 task inbox NAME 확인. 순환 대기는 task board와 task resolve ID로 확인하고 권한 안에서 당사자끼리 해소. 담당자는 검증 후 task reply OWNER ID done \"결과\".",
                "Use task request NAME OWNER FILE \"request\" and add --wait only if blocked. Check task inbox NAME even while waiting. Use task board and task resolve ID to break cycles directly within permissions. After verification, the owner runs task reply OWNER ID done \"result\"."),
            ["finish"]=>Lang.Text(
                "diff FILE 검토와 테스트 후 본인 변경만 task finish NAME FILE... --strict. task check NAME --strict로 확인. 충돌·열린 요청 해소 후 최신 HEAD로 task close NAME --expected-head HEAD.",
                "Review diff FILE and test. Run task finish NAME FILE... --strict for your changes only, then task check NAME --strict. Resolve conflicts and open requests. Verify current HEAD before task close NAME --expected-head HEAD."),
            _=>throw new ArgumentException(GuideUsage)
        };
        return new ConsoleText(text+Environment.NewLine);
    }

    static ConsoleText Help(string command)
    {
        string filters=Lang.Text("\n  --path FILE_OR_DIR (반복 가능, 파일 인수와 합집합) --exclude-path PATH --files-from LIST --cl NAME --ext cpp,h --exclude-generated","\n  --path FILE_OR_DIR (repeatable, combined with file arguments) --exclude-path PATH --files-from LIST --cl NAME --ext cpp,h --exclude-generated");
        string usage=command switch {
            "guide"=>GuideUsage,
            "status" or "check" or "review"=>command+" [FILE...] [--summary | --compact] [--json] [--since-review NAME]"+
                (command=="review"?" [--all | --save NAME]":"")+" [--since NAME] [--fields path,item,group] [--limit N]"+filters+
                Lang.Text("\n  기본 JSON, --compact는 간결한 텍스트, --compact --json은 간결한 JSON. 잠긴 파일이 있는 status는 종료 코드 2.","\n  JSON by default. --compact for brief text, --compact --json for brief JSON. Status exits with code 2 for locked files."),
            "diff"=>"diff [FILE...] [--staged | --unstaged | --since NAME] [--key NAME] [--ignore-format | --style-summary] [--structured]"+filters+
                "\n  --summary | --stat [--by-directory] [--json] | --file-index N | --output FILE | --limit N [--cursor TOKEN]",
            "cl"=>"cl list | cl create NAME | cl rename OLD NEW | cl delete NAME [--if-empty] | cl move NAME FILE_OR_FOLDER/... | cl show NAME | cl claim NAME [--create] FILE... | cl check NAME [--contains] FILE... [--files-from LIST]",
            "history" or "log"=>command+" [FILE] [--limit N]",
            "optimistic"=>"optimistic prepare FILE [--key-stdin] | optimistic prepare --files FILE... | optimistic apply FILE --from PREPARED [--as-task NAME] [--key-stdin]\n  optimistic check FILE [--copy [--key-stdin]] | optimistic apply FILE --expected-hash SHA256 --from PREPARED [--key-stdin]\n  optimistic default FOLDER allow-text|allow-optimistic|key-required|exclusive|clear | optimistic policy NAME FILE allow-optimistic|key-required|exclusive | optimistic allow|revoke NAME FILE",
            "edit"=>"edit prepare FILE [--key-stdin] | edit prepare --files FILE... | edit apply FILE --from PREPARED [--as-task NAME] [--key-stdin]",
            "atomic"=>"atomic default FOLDER allow-text|allow-atomic|key-required|exclusive|clear | atomic policy NAME FILE allow-atomic|key-required|exclusive | atomic allow|revoke NAME FILE | atomic check FILE [--copy [--key-stdin]] | atomic apply FILE --expected-hash SHA256 --from PREPARED [--key-stdin]",
            "task"=>"task close NAME --expected-head HEAD | task board | task progress NAME editing|verifying|verified|ready|blocked PURPOSE | task inbox NAME | task request FROM TO FILE MESSAGE [--wait] | task reply NAME ID fix|allow|handoff|hold|reject|done [NOTE] | task cancel NAME ID\n  task list | task find FILE... | task begin|start NAME FILE... [--allow-optimistic FILE] | task adopt NAME --baseline ID | task extend NAME FILE... | task resume NAME | task check|finish NAME [FILE...] [--inspect FILE (finish)] [--strict] [--conflicts-only] [--limit N] | task review NAME FILE... [--summary] | task checkpoint NAME --fingerprint HASH"+
                "\n  task build NAME hold REASON | clear | start | finish"+
                "\n  task handoff NAME FILE... (--dry-run | --fingerprint HASH [--accept-existing])"+
                "\n  task clear-stale NAME FILE (--dry-run | --fingerprint HASH) | task json-check NAME --since REVIEW (FILE... | --files-from LIST) [--limit N]"+
                "\n  task find FILE... --by-file [--for-task NAME] [--limit N] | task resolve ID [allow --fingerprint HASH | handoff [--fingerprint HASH [--accept-existing] [--accept-others]]]",
            "conflicts"=>"conflicts --task NAME [FILE... | --path DIR]",
            "stats"=>"stats --since 7d [--failures] [--slow]",
            "register"=>"register GIT_ROOT",
            "explain"=>"explain FILE",
            _=>Lang.Text("Git 작업 트리에서 에이전트 작업을 조율합니다.","Coordinate agents in a Git worktree.")+
                "\n  register | guide | status | diff | history | review | task | conflicts | optimistic | edit | cl | explain | stats"
        };
        if(command=="review") usage+="\n  review brief NAME FILE... [--full | --ack HASH | --partial [--ack HASH]]";
        if(command is "status" or "review" or "diff" or "cl") usage+="\n  --expected-head FULL_GIT_OID --expected-cl NAME";
        return new ConsoleText("slate.ps1 [--project SOURCE] [--quiet] [--error-json] "+usage+Environment.NewLine);
    }

    static Store? usageStore;
    static string usageCommand="";
    static object Cli(string[] args)
    {
        var folder=args is ["--project",var path,..]?path:null;
        if(args.FirstOrDefault()=="--project") args=args[2..];
        if(args is ["help",var topic]) return Help(topic);
        if(args is [_,"--help" or "-h"] or ["--help"] or ["-h"] or ["help"])
            return Help(args[0]);
        if(args is ["guide",..var topics]) return Guide(topics);
        if(args is ["cl" or "task" or "optimistic" or "atomic" or "edit",_,"--help" or "-h"] or ["review","brief","--help" or "-h"]) return Help(args[0]);
        if(args is ["register",var source]) {
            var project=new Store(source);
            Remember(project);
            return new {project.Root,project.Repo,head=project.Head()};
        }
        folder??=Store.Discover();
        var store=new Store(folder,true);
        usageCommand=Store.CommandLabel(args);
        if(usageCommand!="stats") usageStore=store;
        return args switch {
            ["review","brief",var name,..var files]=>store.TaskCommand("brief",name,files),
            ["stats",_,..]=>store.UsageStats(args[1..]),
            ["optimistic" or "edit","prepare","--files",..var files]=>store.PrepareMany(files),
            ["optimistic" or "edit","prepare",var file]=>store.AtomicCheck(file,true,false,true),
            ["optimistic" or "edit","prepare",var file,"--key-stdin"]=>store.AtomicCheck(file,true,true,true),
            ["optimistic" or "edit","apply",var file,"--from",var prepared]=>store.AtomicApply(file,null,prepared,false,true),
            ["optimistic" or "edit","apply",var file,"--from",var prepared,"--as-task",var task]=>store.AtomicApply(file,null,prepared,false,true,task),
            ["optimistic" or "edit","apply",var file,"--from",var prepared,"--as-task",var task,"--key-stdin"]=>store.AtomicApply(file,null,prepared,true,true,task),
            ["optimistic" or "edit","apply",var file,"--from",var prepared,"--key-stdin"]=>store.AtomicApply(file,null,prepared,true,true),
            ["optimistic" or "atomic","default",var directory,var mode]=>store.AtomicDefault(directory,CheckoutPolicy.Normalize(mode)),
            ["optimistic" or "atomic","policy",var name,var file,var mode]=>store.AtomicPermission("policy",name,file,CheckoutPolicy.Normalize(mode)),
            ["optimistic" or "atomic","allow" or "revoke",var name,var file]=>store.AtomicPermission(args[1],name,file),
            ["optimistic" or "atomic","check",var file,"--copy","--key-stdin"]=>store.AtomicCheck(file,true,true),
            ["optimistic" or "atomic","apply",var file,"--expected-hash",var hash,"--from",var prepared,"--key-stdin"]=>store.AtomicApply(file,hash,prepared,true),
            ["optimistic" or "atomic","apply",var file,"--from",var prepared,"--expected-hash",var hash,"--key-stdin"]=>store.AtomicApply(file,hash,prepared,true),
            ["optimistic" or "atomic","check",var file]=>store.AtomicCheck(file,false),
            ["optimistic" or "atomic","check",var file,"--copy"]=>store.AtomicCheck(file,true),
            ["optimistic" or "atomic","apply",var file,"--expected-hash",var hash,"--from",var prepared]=>store.AtomicApply(file,hash,prepared),
            ["optimistic" or "atomic","apply",var file,"--from",var prepared,"--expected-hash",var hash]=>store.AtomicApply(file,hash,prepared),
            ["task","board"]=>store.Board(),
            ["task","resolve",var ticket,..var steps]=>store.ResolveRequest(long.Parse(ticket),steps),
            ["task","inbox" or "progress" or "request" or "reply" or "cancel" or "build",var actor,..var parameters]=>store.Coordinate(args[1],actor,parameters),
            ["task","list" or "find",..var filter]=>store.TaskList(args[1],filter),
            ["task",var action,var name,..var tail]=>store.TaskCommand(action,name,tail),
            ["conflicts","--task",var name,..var tail]=>store.TaskCommand("conflicts",name,tail),
            ["explain",var file]=>store.Explain(file),
            ["diff","--staged" or "--unstaged",..var files]=>store.Patch(args[1]=="--staged",files),
            ["status" or "check" or "review" or "diff",..var tail]=>store.Client(args[0]=="check"?"status":args[0],tail),
            ["history" or "log"]=>store.History(),
            ["history" or "log","--limit",var count]=>store.History(null,int.Parse(count)),
            ["history" or "log",var file]=>store.History(file),
            ["history" or "log",var file,"--limit",var count]=>store.History(file,int.Parse(count)),
            ["cl","list"]=>store.Execute("info",new()),
            ["cl","create",var name]=>store.Execute("newGroup",new(Name:name)),
            ["cl","rename",var oldName,var name] when !string.IsNullOrWhiteSpace(name)=>store.Execute("editGroup",new(OldName:oldName,Name:name)),
            ["cl","delete",var name,"--if-empty"] when !string.IsNullOrWhiteSpace(name)=>store.DeleteEmptyGroup(name),
            ["cl","delete",var name] when !string.IsNullOrWhiteSpace(name) && name!="--if-empty"=>store.Execute("editGroup",new(OldName:name,Name:"")),
            ["cl","show" or "check" or "claim" or "move",var name,..var files]=>store.CliGroup(args[1],name,files),
            ["cl",..]=>throw new ArgumentException("cl list | cl create NAME | cl rename OLD NEW | cl delete NAME [--if-empty] | cl move NAME FILE..."),
            _=>throw new ArgumentException(Lang.Text("지원하지 않는 명령입니다. help를 확인하세요.","Unsupported command. See help."))
        };
    }
}

sealed class Window:Form
{
    static string Origin=>"https://standalone.slate.local/index.html"+(Lang.English?"?lang=en":"");
    readonly WebView2 view=new(){Dock=DockStyle.Fill};
    readonly System.Windows.Forms.Timer poll=new(){Interval=30000};
    readonly SemaphoreSlim serial=new(1,1);
    FileSystemWatcher? watcher;
    Store? project;
    readonly string[] args;
    int dirty;
    public Window(string[] args)
    {
        this.args=args;
        Text="AgentSlate";
        Icon=new Icon(Path.Combine(AppContext.BaseDirectory,"www","slate.ico"),SystemInformation.IconSize);
        Width=1380; Height=940; MinimumSize=new Size(840,620);
        StartPosition=FormStartPosition.CenterScreen;
        Controls.Add(view);
        Shown+=async (_,_)=>{
            try {
                CoreWebView2EnvironmentOptions? options=null;
#if SLATE_WEBVIEW_TEST
                // Elevated Windows runners ignore WEBVIEW2_* variables. Only the disposable UI test build uses CDP.
                options=new CoreWebView2EnvironmentOptions {AdditionalBrowserArguments="--remote-debugging-port=0"};
#endif
                var environment=await CoreWebView2Environment.CreateAsync(null,Store.Plain(Path.Combine(Store.Data,"webview")),options);
                await view.EnsureCoreWebView2Async(environment);
                var core=view.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping("standalone.slate.local",Path.Combine(AppContext.BaseDirectory,"www"),CoreWebView2HostResourceAccessKind.DenyCors);
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=Origin;
                core.NewWindowRequested+=(_,e)=>e.Handled=true;
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.WebMessageReceived+=Receive;
                core.Navigate(Origin);
                poll.Tick+=(_,_)=>Send(new {type="changed"});
                poll.Start();
            } catch(Exception e){MessageBox.Show(e.Message);Close();}
        };
        FormClosed+=(_,_)=>{watcher?.Dispose();poll.Dispose();Icon?.Dispose();};
        FormClosing+=(_,e)=>{if(serial.CurrentCount==0 && e.CloseReason==CloseReason.UserClosing) e.Cancel=true;};
    }

    void Send(object value)
    {
        if(!IsDisposed && view.CoreWebView2!=null) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value,Store.Json));
    }
    object? Open(string? path)
    {
        if(path==null)
        {
            using var picker=new FolderBrowserDialog {Description=Lang.Text("원본 프로젝트 폴더","Source project folder"),UseDescriptionForTitle=true,ShowNewFolderButton=false};
            if(picker.ShowDialog(this)!=DialogResult.OK) return null;
            path=picker.SelectedPath;
        }
        var next=new Store(path);
        var fs=new FileSystemWatcher(next.Root){IncludeSubdirectories=true,InternalBufferSize=65536,
            NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName|NotifyFilters.DirectoryName};
        void Notify(string? file) {
            if(Interlocked.Exchange(ref dirty,1)!=0 || IsDisposed) return;
            try {BeginInvoke(()=>{Interlocked.Exchange(ref dirty,0);Send(new {type="changed"});});}
            catch(InvalidOperationException){}
        }
        fs.Created+=(_,e)=>Notify(e.FullPath);
        fs.Changed+=(_,e)=>Notify(e.FullPath);
        fs.Deleted+=(_,e)=>Notify(e.FullPath);
        fs.Renamed+=(_,e)=>Notify(null);
        fs.Error+=(_,e)=>Notify(null);
        try {
            fs.EnableRaisingEvents=true;
            Program.Remember(next);
            var info=next.Execute("info",new());
            watcher?.Dispose(); watcher=fs; project=next;
            return info;
        } catch {fs.Dispose();throw;}
    }
    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if(e.Source!=Origin) return;
        var json=e.WebMessageAsJson;
        string? id=null;
        await serial.WaitAsync();
        try {
            using var doc=JsonDocument.Parse(json);
            var msg=doc.RootElement;
            id=msg.GetProperty("id").GetString();
            var command=msg.GetProperty("command").GetString()!;
            var payload=msg.GetProperty("payload").Deserialize<Request>(Store.Json)!;
            object? result;
            if(command=="bootstrap")
            {
                var recent=Program.Recent();
                string? path=project?.Root??(args is ["--project",var explicitPath]?explicitPath:recent.FirstOrDefault());
                var workspace=project==null && args is ["--register"]?Open(null):Directory.Exists(path)?Open(path):null;
                result=new {recent,workspace};
            }
            else if(command=="switchLanguage")
            {
                Lang.English=!Lang.English;
                view.CoreWebView2.Navigate(Origin);
                return;
            }
            else if(command is "open" or "browse") result=Open(payload.Path);
            else {
                var store=project??throw new IOException(Lang.Text("프로젝트를 선택하세요.","Select a project."));
                if(msg.GetProperty("root").GetString()!=store.Root) throw new IOException(Lang.Text("프로젝트가 바뀌었습니다.","Project changed."));
                result=await Task.Run(()=>store.Execute(command,payload));
            }
            Send(new {id,ok=true,result});
        } catch(Exception ex){Send(new {id,ok=false,error=ex.Message});}
        finally {serial.Release();}
    }
}

