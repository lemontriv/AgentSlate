using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Git blobs are read on demand. A dirty review entry has a digest but no stored content.
record Blob(string Hash,long Size,string? Revision,string IndexId="");
record Snapshot(string Revision,Dictionary<string,Blob> Files);
record Selection(string Path,string? Hash,long Size,string Code="",string IndexId="")
{
    public bool Conflicted=>Code is "UU" or "DD" or "AU" or "UA" or "DU" or "UD" or "AA";
    public bool Staged=>Code.Length==2 && Code[0] is not ('.' or '?');
    public bool Unstaged=>Code.Length==2 && Code[1]!='.';
}
sealed class ExcludedPathException(string path):IOException(Lang.Text("제외된 경로: ","Excluded path: ")+path);
class Settings
{
    public List<Activity> Events {get;set;} = [];
    public List<WorkRequest> Requests {get;set;} = [];
    public Dictionary<string,WorkTask> Tasks {get;set;} = [];
    public List<string> Groups {get;set;} = [];
    public Dictionary<string,string> Assigned {get;set;} = [];
    public Dictionary<string,string> AtomicDefaults {get;set;} = [];
    public Dictionary<string,AtomicKey> AtomicKeys {get;set;} = [];
}

sealed partial class Store
{
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public static readonly string Home=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    public static readonly string Data=Path.Combine(Home,"data","git");
    public readonly string Root,Repo;
    readonly string prefs;
    readonly GitWorkspace git;
    readonly PendingStore pendingStore;

    public static string Plain(string path)
    {
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(full.StartsWith(@"\\") || Path.GetPathRoot(full)==full) throw new IOException(Lang.Text("로컬 하위 폴더를 선택하세요.","Choose a local subfolder."));
        for(string? item=full;item!=null;item=Path.GetDirectoryName(item))
        {
            try {
                if(File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(Lang.Text("링크 경로는 지원하지 않습니다.","Linked paths are unsupported."));
            } catch(FileNotFoundException) {} catch(DirectoryNotFoundException) {}
        }
        return full;
    }
    static bool Inside(string path,string root)=> (path+"\\").StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase);
    public Store(string source,bool existingOnly=false)
    {
        Root=Plain(source);
        if(!Directory.Exists(Root) || Inside(Home,Root) || Inside(Root,Home))
            throw new IOException(Lang.Text("AgentSlate 설치 폴더와 분리된 원본 폴더를 선택하세요.","Choose a source folder separate from the AgentSlate installation."));
        git=new GitWorkspace(Root);
        var id=HashText(Root.ToUpperInvariant())[..24];
        Repo=Plain(Path.Combine(Data,id));
        prefs=Path.Combine(Repo,"pending.json");
        pendingStore=new(Repo,prefs);
        var profile=Path.Combine(Repo,"source.json");
        if(existingOnly)
        {
            if(!Directory.Exists(Repo) || !File.Exists(profile)) throw new IOException(Lang.Text("등록된 저장소가 없습니다.","No registered repository."));
        }
        else
        {
            Directory.CreateDirectory(Repo);
            if(!File.Exists(profile)) Write(profile,Root);
        }
        if(!Root.Equals(Read<string>(profile),StringComparison.OrdinalIgnoreCase)) throw new IOException(Lang.Text("프로젝트 경로 불일치","Project path mismatch"));
    }

    public static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(Plain(path)),Json) ?? throw new IOException(Lang.Text("기록 손상","Corrupt history"));
    public static void Write(string path,object value,bool replace=false)
    {
        Plain(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { JsonSerializer.Serialize(stream,value,Json); stream.Flush(true); }
            File.Move(temp,path,replace);
        } finally { File.Delete(temp); }
    }
    public FileStream Gate()=>pendingStore.Gate(false);
    FileStream Gate(bool readOnly)=>pendingStore.Gate(readOnly);
    Settings Load()=>pendingStore.Load();
    static string HashText(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string HashFile(string path)
    {
        using var stream=File.OpenRead(Plain(path));
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static readonly HashSet<string> Excluded=new(StringComparer.OrdinalIgnoreCase)
        {"bin","obj","node_modules","__pycache__","Binaries","Intermediate","DerivedDataCache","Saved"};
    // Ignore rules filter working changes, never the stored snapshot.
    sealed class IgnoreRules
    {
        readonly List<(string Pattern,bool Include,bool Directory,bool Rooted)> rules = [];
        public bool IncludeAgents { get; private set; }

        public IgnoreRules(string root)
        {
            var file=Path.Combine(root,".slateignore");
            if(!File.Exists(file)) return;
            foreach(var raw in File.ReadLines(Plain(file)))
            {
                var line=raw.Trim();
                if(line.Length==0 || line.StartsWith('#')) continue;
                bool include=line.StartsWith('!');
                if(include) line=line[1..];
                var pattern=line.Trim('/');
                if(pattern.Length==0) continue;
                if(pattern.Equals(".agents",StringComparison.OrdinalIgnoreCase) && line.EndsWith('/'))
                    IncludeAgents=include;
                rules.Add((pattern,include,line.EndsWith('/'),line.StartsWith('/') || pattern.Contains('/')));
            }
        }

        public bool Includes(string path,bool tracked=false)=>Includes(path,out _,tracked);
        public bool Includes(string path,out string? matched,bool tracked=false)
        {
            matched=null;
            if(path.Equals(".slateignore",StringComparison.OrdinalIgnoreCase)) return true;
            if(!tracked && path.StartsWith(".agents/",StringComparison.OrdinalIgnoreCase) && !IncludeAgents) return false;
            bool include=true;
            foreach(var rule in rules)
            {
                var start=0;
                while(true)
                {
                    int slash=path.IndexOf('/',start);
                    if(slash<0 && rule.Directory) break;
                    int end=slash<0 ? path.Length : slash;
                    var candidate=path.AsSpan(rule.Rooted ? 0 : start,end-(rule.Rooted ? 0 : start));
                    if(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(rule.Pattern,candidate,true))
                    {
                        include=rule.Include;
                        matched=(include?"!":"")+(rule.Rooted?"/":"")+rule.Pattern+(rule.Directory?"/":"");
                        break;
                    }
                    if(slash<0) break;
                    start=slash+1;
                }
            }
            return include;
        }
    }

    FileSystemInfo? Lookup(string path,bool exact,bool reportExcluded=false)
    {
        FileSystemInfo entry=new DirectoryInfo(Root);
        foreach(var part in path.Split('/'))
        {
            if(entry is not DirectoryInfo parent) return null;
            var child=parent.EnumerateFileSystemInfos(part).FirstOrDefault(item=>
                item.Name.Equals(part,exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
            if(child==null) return null;
            if(child.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
               !Allowed(child.Name,child is DirectoryInfo,parent.FullName==Root))
            {
                if(reportExcluded) throw new ExcludedPathException(path);
                return null;
            }
            entry=child;
        }
        return entry;
    }

    static bool Allowed(string name,bool folder,bool atRoot)
    {
        if(atRoot && (name.Equals(folder ? ".agents" : ".slateignore",StringComparison.OrdinalIgnoreCase) ||
            folder && name.Equals(".github",StringComparison.OrdinalIgnoreCase))) return true;
        if(name.StartsWith('.') && (folder || name.ToLowerInvariant() is not (".gitignore" or ".gitattributes" or ".editorconfig"))) return false;
        if(Regex.IsMatch(name,@"(?i)(^|[._-])(secrets?|credentials?)([._-]|$)")) return false;
        return folder?!Excluded.Contains(name):Path.GetExtension(name).ToLowerInvariant() is not (".key" or ".pem" or ".pfx" or ".p12" or ".snk");
    }
    string Relative(string path,bool folder=false)
    {
        var parts=path.Replace('\\','/').Split('/');
        for(int i=0;i<parts.Length;i++)
        {
            var p=parts[i];
            if(p.Length==0 || p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
               Regex.IsMatch(p,@"(?i)^(con|nul|prn|aux|com\d|lpt\d)(\.|$)"))
                throw new IOException(Lang.Text("잘못된 경로: ","Invalid path: ")+path);
        }
        for(int i=0;i<parts.Length;i++)
            if(!Allowed(parts[i],folder || i<parts.Length-1,i==0)) throw new ExcludedPathException(path);
        return string.Join('/',parts);
    }
    string Source(string path)=>Plain(Path.Combine(Root,Relative(path)));
    Selection Inspect(string path)
    {
        var file=new FileInfo(Source(path));
        try {
            if(File.GetAttributes(file.FullName).HasFlag(FileAttributes.Directory)) return new(path,null,0);
        }
        catch(FileNotFoundException) { return new(path,null,0); }
        catch(DirectoryNotFoundException) { return new(path,null,0); }
        return new(path,HashFile(file.FullName),file.Length);
    }

    public string Head()=>git.Head();
    Snapshot At(string revision)=>new(revision,git.Tree(revision,Visible));
    bool Visible(string path)
    {
        try { return !path.EndsWith('/') && Relative(path)==path; }
        catch(IOException) { return false; }
    }

    // Git supplies the worktree change set, including index-only edits and untracked files.
    Dictionary<string,GitWorkspace.Entry> ChangesFor(Snapshot head,params string[] paths)
    {
        var rules=new IgnoreRules(Root);
        return git.Status(paths).Where(p=>Visible(p.Key) && rules.Includes(p.Key,head.Files.ContainsKey(p.Key)))
            .ToDictionary();
    }

    Selection InspectChange(string path,GitWorkspace.Entry entry)
    {
        var file=Lookup(path,true,true);
        var current=file is FileInfo ? Inspect(path) : new Selection(path,null,0);
        return current with {Code=entry.Code,IndexId=entry.IndexId};
    }

    Selection[] Selected(string[] paths,Snapshot head)
    {
        var targets=paths.Select(p=>Relative(p)).Distinct().Order(StringComparer.Ordinal).ToArray();
        if(targets.Length==0) throw new ArgumentException("FILE");
        var changed=ChangesFor(head,targets);
        return targets.Select(path=>{
            if(!changed.TryGetValue(path,out var entry)) throw new IOException(Lang.Text("변경 없음: ","No changes: ")+path);
            if(entry.Conflict) throw new CliConflict(Lang.Text("Git 충돌: ","Git conflict: ")+path);
            return InspectChange(path,entry);
        }).ToArray();
    }

    void RequireEditable(string path)
    {
        if(git.Ignored(path) || ParentFiles(path).Any(p=>Path.Exists(Path.Combine(Root,p,".git"))))
            throw new ExcludedPathException(path);
        if(git.Status(path).GetValueOrDefault(path)?.Conflict==true)
            throw new CliConflict(Lang.Text("먼저 Git 충돌을 해결하세요: ","Resolve the Git conflict first: ")+path);
    }

    static string Fingerprint(string head,Selection[] files)=>HashText(JsonSerializer.Serialize(new {head,files},Json));

    static IEnumerable<string> ParentFiles(string path)
    {
        for(var i=path.IndexOf('/');i>=0;i=path.IndexOf('/',i+1)) yield return path[..i];
    }
}

