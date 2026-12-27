using System.Text.Json;

record ConsoleText(string Value);
record ReviewScope(string[] Roots,string[] Paths,string[] Excluded);
record ReviewPoint(string Name,string Revision,string Fingerprint,DateTimeOffset Created,Dictionary<string,Blob> Files,ReviewScope? Scope=null)
{
    // A missing working file can still have a changed index entry.
    public Dictionary<string,string> Deleted {get;init;}=[];
}

sealed partial class Store
{
    // Resolve without instantiating Store, whose constructor creates project files.
    public static string Discover()
    {
        for(var d=new DirectoryInfo(Environment.CurrentDirectory); d.Parent!=null; d=d.Parent)
        {
            string root=Plain(d.FullName);
            var file=Plain(Path.Combine(Data,HashText(root.ToUpperInvariant())[..24],"source.json"));
            if(File.Exists(file) && root.Equals(Read<string>(file),StringComparison.OrdinalIgnoreCase)) return root;
        }
        throw new IOException(Lang.Text("등록된 상위 프로젝트가 없습니다. --project PATH 또는 register PATH를 사용하세요.","No registered parent project. Use --project PATH or register PATH."));
    }

    sealed class Options
    {
        public bool All,Summary,Stat,Json,Generated,IgnoreStyle,Compact,DryRun,Structured,ByDirectory,Strict,OnlyConflicts;
        public string? Output,Adopt;
        public bool AcceptExisting,TotalsOnly,StyleSummary;
        public bool ByFile;
        public string? ForTask;
        public int? FileIndex;
        public string? Save,Since,Group,Key,Proof,Cursor,ExpectedCl;
        public int? Limit;
        public string? ExpectedHead;
        public string[]? Fields;
        public HashSet<string> Excluded=new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string>? Extensions;
        public List<string> Roots=new();
        public List<string> Paths=new();
        public List<string> InspectOnly=new(),AllowAtomic=new();
        public bool Scoped=>Roots.Count>0 || Paths.Count>0;
        public bool Excludes(string path)=>Excluded.Count>0 && (Excluded.Contains(path) || ParentFiles(path).Any(Excluded.Contains));
        public bool Contains(string path)=>Paths.Contains(path,StringComparer.Ordinal) || Roots.Any(r=>Under(path,r));
        static bool Under(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase);
        public void Restrict(ReviewScope scope,bool begin=false)
        {
            if(scope.Paths.Length+scope.Roots.Length==0) throw new IOException(Lang.Text("저장된 검토 범위가 비어 있습니다.","Saved review scope is empty."));
            if(!Scoped)
            {
                Roots.AddRange(scope.Roots);
                Paths.AddRange(scope.Paths);
            }
            else
            {
                int roots=Roots.Distinct().Count(r=>!scope.Roots.Any(s=>Under(r,s)));
                int files=Paths.Distinct().Count(p=>!scope.Paths.Contains(p) && !scope.Roots.Any(s=>Under(p,s)));
                if(roots+files>0)
                    throw new IOException(Lang.Text("저장된 검토 범위를 벗어났습니다.","Outside the saved review scope.")+(begin
                        ? (Lang.English ? $" New paths: {files} files, {roots} folders. Check ownership and diff, add only new files with task extend NAME FILE..., then resume with task begin NAME FILE..." : $" 새 파일 경로 {files}개, 폴더 {roots}개. 담당과 diff 확인 후 새 파일만 task extend NAME FILE...로 추가하고 task begin NAME FILE...로 재개하세요.")
                        : ""));
            }
            Excluded.UnionWith(scope.Excluded);
        }
        public Options(string command,string[] args)
        {
            bool diff=command=="diff", review=command=="review";
            bool positional=false;
            HashSet<string> used=[];
            for(int i=0;i<args.Length;i++)
            {
                string arg=args[i];
                string Value()=>++i<args.Length && args[i].Length>0 ? args[i]:throw new IOException(arg+Lang.Text(" 값 필요"," requires a value"));
                if(positional || !arg.StartsWith('-')) { Paths.Add(arg.Replace('\\','/')); continue; }
                if(!used.Add(arg) && arg is not ("--path" or "--exclude-path" or "--inspect" or "--allow-optimistic" or "--allow-atomic")) throw new IOException(Lang.Text("중복 옵션: ","Duplicate option: ")+arg);
                switch(arg)
                {
                    case "--": positional=true; break;
                    case "--by-file" when command=="task-find": ByFile=true; break;
                    case "--for-task" when command=="task-find": ForTask=Value(); break;
                    case "--allow-optimistic" or "--allow-atomic" when command=="begin":
                        string shared=Value().Replace('\\','/');
                        AllowAtomic.Add(shared);
                        Paths.Add(shared);
                        break;
                    case "--json": Json=true; break;
                    case "--strict" when command is "task-check" or "finish": Strict=true; break;
                    case "--conflicts-only" when command is "task-check" or "finish": OnlyConflicts=true; break;
                    case "--inspect" when command=="finish": InspectOnly.Add(Value().Replace('\\','/')); break;
                    case "--baseline" when command=="adopt": Adopt=Value(); break;
                    case "--output" when diff: Output=Value(); break;
                    case "--file-index" when diff: FileIndex=int.Parse(Value()); break;
                    case "--by-directory" when diff: ByDirectory=Stat=true; break;
                    case "--summary" when diff: Summary=Stat=true; break;
                    case "--all" when review: All=true; break;
                    case "--save" when review: Save=Value(); break;
                    case "--since":
                    case "--since-review":
                        if(Since!=null) throw new IOException(Lang.Text("검토 기준을 하나만 지정하세요.","Specify only one review baseline."));
                        Since=Value(); break;
                    case "--files-from": Paths.AddRange(ReadPaths(Value())); break;
                    case "--exclude-path": Excluded.Add(Value().Replace('\\','/').TrimEnd('/')); break;
                    case "--expected-head": ExpectedHead=Value(); break;
                    case "--expected-cl": ExpectedCl=++i<args.Length ? args[i] : throw new IOException(Lang.Text("--expected-cl 값 필요","--expected-cl requires a value")); break;
                    case "--dry-run" when command=="handoff": DryRun=true; break;
                    case "--accept-existing" when command=="handoff": AcceptExisting=true; break;


                    case "--fields" when !diff:
                        Fields=ParseFields(Value(),"path,item,group,code,staged,unstaged,conflicted,changed,hash,size,previousHash,fingerprint"); break;

                    case "--stat" when diff: Stat=true; break;
                    case "--structured" when diff: Structured=true; break;
                    case "--limit":
                        if(!int.TryParse(Value(),out int n) || n<(diff?2:1)) throw new IOException(Lang.Text("잘못된 --limit 값입니다.","Invalid --limit value."));
                        Limit=n; break;
                    case "--cursor" when diff: Cursor=Value(); break;
                    case "--compact" when !diff: Compact=true; break;
                    case "--compact" when diff: Stat=true; break;
                    case "--summary" when !diff: Summary=true; break;
                    case "--key" when diff: Key=Value(); break;
                    case "--ignore-format" when diff: IgnoreStyle=true; break;
                    case "--style-summary" when diff: StyleSummary=true; break;
                    case "--path": Roots.Add(Value().Replace('\\','/').TrimEnd('/')); break;
                    case "--cl": Group=Value(); break;
                    case "--ext":
                        Extensions=Value().Split(',',StringSplitOptions.TrimEntries).Select(x=>x.TrimStart('.')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        break;
                    case "--exclude-generated": Generated=true; break;
                    case "--fingerprint" when command=="handoff": Proof=Value(); break;

                    default: throw new ArgumentException(Lang.Text("지원하지 않는 옵션: ","Unsupported option: ")+arg);
                }
            }
            if(StyleSummary && (IgnoreStyle || Json || Stat))
                throw new IOException(Lang.Text("--style-summary는 텍스트 diff에서만 사용하며 --ignore-format과 함께 쓸 수 없습니다.","--style-summary requires a text diff and cannot be combined with --ignore-format."));
            if(Output!=null && Limit!=null) throw new IOException(Lang.Text("--output은 전체 비교만 저장합니다.","--output saves full comparisons only."));
            if(Cursor!=null && Limit==null) throw new IOException(Lang.Text("--cursor에는 --limit이 필요합니다.","--cursor requires --limit."));
            foreach(var path in Excluded)
                if(path.Split('/').Any(p=>p.Length==0 || p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                    throw new IOException(Lang.Text("잘못된 제외 경로: ","Invalid excluded path: ")+path);
            if(Compact && Summary) throw new IOException(Lang.Text("--compact와 --summary 중 하나만 지정하세요.","Choose either --compact or --summary."));
            if(Fields!=null && Compact) throw new IOException(Lang.Text("--compact와 --fields는 함께 사용할 수 없습니다. 선택한 필드만 받으려면 --compact를 빼세요.","Cannot combine --compact and --fields. Omit --compact for selected fields."));
            if(Fields!=null && Summary) throw new IOException(Lang.Text("--summary와 --fields는 함께 사용할 수 없습니다. 파일별 필드가 필요하면 --summary를 빼세요.","Cannot combine --summary and --fields. Omit --summary for per-file fields."));
            if(Summary && Limit!=null) throw new IOException(Lang.Text("--summary와 --limit은 함께 사용할 수 없습니다. 합계만 필요하면 --limit을 빼세요.","Cannot combine --summary and --limit. Omit --limit for totals."));
            if(All && Paths.Count>0 ||
               Save!=null && (Group!=null || Extensions!=null || Generated || Since!=null || !Scoped && Excluded.Count>0))
                throw new IOException(Lang.Text("검토 저장은 전체 또는 명시한 파일·폴더 범위로 지정하세요.","Save a full review or specify files or folders explicitly."));


            if(review && !All && Save==null && !Scoped && Group==null && Extensions==null && !Generated && Since==null)
                throw new IOException(Lang.Text("파일 또는 --all을 지정하세요.","Specify files or --all."));
        }

        public bool Match(string path,string group)
        {
            if(Excludes(path)) return false;
            if(Group!=null && !Group.Equals(group,StringComparison.OrdinalIgnoreCase)) return false;
            if(Extensions!=null && !Extensions.Contains(Path.GetExtension(path).TrimStart('.'))) return false;
            if(Generated && (path.StartsWith("Source/Design/Json/",StringComparison.OrdinalIgnoreCase) ||
                path.Split('/').Contains("Generated",StringComparer.OrdinalIgnoreCase) ||
                path.EndsWith(".generated.h",StringComparison.OrdinalIgnoreCase))) return false;
            return true;
        }
    }

    string ReviewPath(string name)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length>100) throw new IOException(Lang.Text("검토 이름은 1~100자입니다.","Review names must be 1–100 characters long."));
        return Plain(Path.Combine(Repo,"reviews",HashText(name)+".json"));
    }

    void SavePoint(string name,Snapshot head,Selection[] selection,Options opts)
    {
        if(selection.Any(f=>f.Conflicted)) throw new CliConflict(Lang.Text("먼저 Git 충돌을 해결하세요.","Resolve Git conflicts first."));
        string file=ReviewPath(name);
        if(File.Exists(file)) throw new IOException(Lang.Text("이미 저장된 검토 이름입니다. 새 이름을 사용하세요.","Review name already in use. Choose another name."));
        var scope=opts.Scoped ? new ReviewScope(opts.Roots.ToArray(),opts.Paths.ToArray(),opts.Excluded.ToArray()) : null;
        var files=scope==null ? new Dictionary<string,Blob>(head.Files) :
            head.Files.Where(p=>opts.Contains(p.Key) && !opts.Excludes(p.Key)).ToDictionary();
        foreach(var item in selection)
        {
            if(item.Hash==null) files.Remove(item.Path);
            else files[item.Path]=new(item.Hash,item.Size,null,item.IndexId);
        }
        // Also reject new paths or previously unmodified files changed during capture.
        if(!Scan(head,head.Files,opts,Load()).SequenceEqual(selection))
            throw new IOException(Lang.Text("저장 중 변경되었습니다. 다시 검토하세요.","Changed while saving. Review again."));
        CheckHead(head.Revision,Head());
        Write(file,new ReviewPoint(name,head.Revision,Fingerprint(head.Revision,selection),DateTimeOffset.UtcNow,files,scope) {
            Deleted=selection.Where(f=>f.Hash==null).ToDictionary(f=>f.Path,f=>f.IndexId)
        });
    }

    record PathNote(string Path,string State);

    Selection[] Scan(Snapshot head,Dictionary<string,Blob> basis,Options opts,Settings settings,List<PathNote>? notes=null,Dictionary<string,string>? deleted=null)
    {
        var rules=new IgnoreRules(Root);
        var exact=opts.Paths.Where(p=>!opts.Excludes(p)).Distinct().ToArray();
        foreach(var path in exact) Relative(path);
        foreach(var root in opts.Roots)
        {
            // --path also accepts files, including tracked files deleted from disk.
            var name=Path.GetFileName(root);
            bool dotFile=name.StartsWith('.') && Allowed(name,false,!root.Contains('/'));
            Relative(root,folder:!dotFile);
        }
        bool Match(string p)=>(!opts.Scoped || opts.Contains(p)) &&
            opts.Match(p,settings.Assigned.GetValueOrDefault(p,"")) && rules.Includes(p,head.Files.ContainsKey(p));
        var scope=exact.Concat(opts.Roots).ToArray();
        // Avoid exceeding the Windows command length for manifests. Always filter below.
        var entries=ChangesFor(head,scope.Sum(p=>p.Length+3)<16000?scope:[]);
        IEnumerable<string> candidates=entries.Keys;
        bool againstHead=ReferenceEquals(head.Files,basis);
        if(!againstHead)
            candidates=candidates.Union(basis.Keys.Union(head.Files.Keys).Where(p=>basis.GetValueOrDefault(p)!=head.Files.GetValueOrDefault(p)));
        List<Selection> result=[];
        foreach(var path in candidates.Where(Match).Order(StringComparer.Ordinal))
        {
            try
            {
                var prior=basis.GetValueOrDefault(path);
                var blob=head.Files.GetValueOrDefault(path);
                var item=entries.TryGetValue(path,out var entry)?InspectChange(path,entry):
                    new Selection(path,blob?.Hash,blob?.Size??0);
                if(againstHead || item.Hash!=prior?.Hash || item.IndexId!=(prior?.IndexId??deleted?.GetValueOrDefault(path)??"")) result.Add(item);
            }
            catch(IOException e) when(notes!=null && (e.HResult & 0xffff) is 32 or 33)
            {
                notes.Add(new(path,"locked"));
            }
        }
        foreach(var path in exact)
        {
            if(entries.ContainsKey(path) && Match(path)) continue;
            bool tracked=head.Files.ContainsKey(path);
            if(!rules.Includes(path,tracked) || !tracked && git.Ignored(path))
            {
                if(notes==null) throw new ExcludedPathException(path);
                notes.Add(new(path,"excluded"));
            }
            else if(!Match(path)) notes?.Add(new(path,"filtered"));
            else if(!tracked && !basis.ContainsKey(path) && Lookup(path,true,true)==null)
            {
                if(notes==null && opts.Save==null && opts.Since==null)
                    throw new IOException(Lang.Text("파일이 없습니다. status로 확인하세요: ","Missing file. Check status: ")+path);
                notes?.Add(new(path,"missing"));
            }
            else if(!result.Any(f=>f.Path==path)) notes?.Add(new(path,"unchanged"));
        }
        return result.ToArray();
    }

    FileStream ReviewGate()
    {
        try { return Gate(); }
        catch(UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException(Lang.Text("검토 중 배정과 변경 상태를 고정하려면 write.lock 생성 및 읽기·쓰기 권한이 필요합니다. 지문을 발급하지 않았습니다.","Review needs permission to create, read and write write.lock to freeze assignments and changes. No fingerprint issued."),ex);
        }
        catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33)
        {
            throw new IOException(Lang.Text("다른 작업이 write.lock을 사용 중입니다. 지문을 발급하지 않았습니다. 잠시 후 같은 검토를 다시 실행하세요.","Another task holds write.lock. No fingerprint issued. Retry this review shortly."),ex.HResult);
        }
    }

    public object Client(string command,string[] args)
    {
        var opts=new Options(command,args);
        using var gate=opts.Save!=null || opts.ExpectedCl!=null ? (command=="review"?ReviewGate():Gate()):null;
        var head=At(Head());
        CheckHead(opts.ExpectedHead,head.Revision);
        var point=opts.Since==null ? null:Read<ReviewPoint>(ReviewPath(opts.Since));
        if(point?.Scope!=null) opts.Restrict(point.Scope);
        var basis=point?.Files??head.Files;
        var settings=Load();
        if(opts.ExpectedCl!=null && opts.Paths.Count>0) CheckGroup(settings,opts.Paths.Select(p=>Relative(p)),opts.ExpectedCl);
        List<PathNote> notes=[];
        var selected=Scan(head,basis,opts,settings,command=="status"?notes:null,point?.Deleted);
        if(opts.ExpectedCl!=null) CheckGroup(settings,selected.Select(f=>f.Path),opts.ExpectedCl);
        if(Head()!=head.Revision) throw new IOException(Lang.Text("검토 중 Git HEAD가 변경되었습니다. 다시 실행하세요.","Git HEAD changed during review. Retry."));
        string Kind(Selection f)=>f.Conflicted?"conflict":f.Hash==null?"deleted":basis.ContainsKey(f.Path)?"modified":"added";
        string Group(Selection f)=>settings.Assigned.GetValueOrDefault(f.Path,"");
        int? unchanged=command=="status" && opts.Summary?notes.RemoveAll(n=>n.State=="unchanged"):null;
        var summary=new {total=selected.Length,conflicts=selected.Count(f=>f.Conflicted),staged=selected.Count(f=>f.Staged),unstaged=selected.Count(f=>f.Unstaged),unchanged,added=selected.Count(f=>Kind(f)=="added"),
            modified=selected.Count(f=>Kind(f)=="modified"),deleted=selected.Count(f=>Kind(f)=="deleted"),
            folders=selected.GroupBy(f=>FolderOf(f.Path)).Select(g=>new {path=g.Key,count=g.Count()})};
        if(command=="diff") return RenderDiff(selected,basis,opts,summary,head.Revision,point?.Revision);
        if(opts.Save!=null) SavePoint(opts.Save,head,selected,opts);
        bool complete=!notes.Any(n=>n.State=="locked");
        bool truncated=opts.Limit<selected.Length;
        string? fingerprint=complete && !truncated && summary.conflicts==0 ? Fingerprint(head.Revision,selected) : null;
        if(truncated) selected=selected.Take(opts.Limit!.Value).ToArray();
        object output;
        if(opts.Compact)
        {
            var files=selected.Select(f=>new {f.Path,item=Kind(f),group=Group(f)});
            if(opts.Json)
                output=new {head=head.Revision,complete,truncated,files,notes,fingerprint,
                    summary=new {summary.total,summary.added,summary.modified,summary.deleted}};
            else
            {
                var lines=new List<string> { (Lang.English ? $"{head.Revision} | Changes {summary.total} | Added {summary.added} Modified {summary.modified} Deleted {summary.deleted}" : $"{head.Revision} | 변경 {summary.total} | 추가 {summary.added} 수정 {summary.modified} 삭제 {summary.deleted}") };
                foreach(var f in files)
                    lines.Add($"{char.ToUpperInvariant(f.item[0])} {f.Path}"+(f.group==""?"":$"  [{f.group}]"));
                foreach(var note in notes) lines.Add($"[{note.State}] {note.Path}");
                if(truncated) lines.Add((Lang.English ? $"[Showing] {selected.Length}/{summary.total}" : $"[일부 표시] {selected.Length}/{summary.total}"));
                else if(command=="review") lines.Add("fingerprint "+fingerprint);
                output=new ConsoleText(string.Join(Environment.NewLine,lines)+Environment.NewLine);
            }
        }
        else
        {
            var files=selected.Select(f=>new {f.Path,item=Kind(f),group=Group(f),
                f.Code,f.Staged,f.Unstaged,f.Conflicted,changed=true,f.Hash,f.Size,
                previousHash=basis.GetValueOrDefault(f.Path)?.Hash,
                fingerprint=f.Conflicted?null:HashText(JsonSerializer.Serialize(f,Json))});
            output=new {project=Root,branch=git.Branch(),head=head.Revision,groups=settings.Groups,checkedAt=DateTimeOffset.UtcNow,
                files=opts.Summary?null:ProjectFields(files,opts.Fields),summary,paths=opts.Summary || opts.Fields!=null?null:selected.Select(f=>f.Path),
                fingerprint,saved=opts.Save,sinceReview=point?.Name,baseRevision=point?.Revision??head.Revision,complete,truncated,notes};
        }
        return complete ? output : new IncompleteStatus(output);
    }

    static string FolderOf(string path)=>path.Contains('/') ? path[..path.LastIndexOf('/')] : ".";
}

