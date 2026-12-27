using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

// The only Git boundary. Commands read a local worktree and never take optional index locks.
sealed class GitWorkspace
{
    internal const string Unborn="unborn";
    readonly string root;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly string Executable=FindGit();

    static string FindGit()
    {
        foreach(var dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator))
        {
            var path=Path.Combine(dir.Trim('"'),"git.exe");
            if(Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        return "";
    }

    internal GitWorkspace(string directory)
    {
        root=directory;
        if(Executable=="") throw new IOException(Lang.Text("Git for Windows를 설치하고 PATH를 확인하세요.","Install Git for Windows and check PATH."));
        var marker=Path.Combine(root,".git");
        if(!Path.Exists(marker) || !Path.GetFullPath(Text("rev-parse","--show-toplevel")).Equals(root,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(Lang.Text("기존 Git 작업 트리의 최상위 폴더를 선택하세요.","Select the root of an existing Git worktree."));
    }

    byte[] Run(string[] args,int allowed=0,int limit=64*1024*1024)
    {
        var info=new ProcessStartInfo(Executable) {
            WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true,StandardErrorEncoding=Encoding.UTF8
        };
        foreach(var key in new[]{"GIT_DIR","GIT_WORK_TREE","GIT_INDEX_FILE","GIT_COMMON_DIR","GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES","GIT_PREFIX","GIT_NAMESPACE","GIT_LITERAL_PATHSPECS","GIT_GLOB_PATHSPECS","GIT_NOGLOB_PATHSPECS","GIT_ICASE_PATHSPECS","GIT_CONFIG_PARAMETERS","GIT_CONFIG_COUNT"})
            info.Environment.Remove(key);
        info.Environment["GIT_TERMINAL_PROMPT"]="0";
        info.Environment["GIT_NO_LAZY_FETCH"]="1";
        info.Environment["GIT_ALLOW_PROTOCOL"]="";
        info.Environment["GIT_OPTIONAL_LOCKS"]="0";
        // check-ignore rejects Git's literal pathspec flag. Paths have passed Windows validation.
        if(args[0]!="check-ignore") info.ArgumentList.Add("--literal-pathspecs");
        foreach(var arg in new[]{"--no-pager","--no-replace-objects","-c","core.fsmonitor=false",
            "-c","color.ui=false","-c","core.quotePath=false","-c","log.showSignature=false"})
            info.ArgumentList.Add(arg);
        foreach(var arg in args) info.ArgumentList.Add(arg);
        using var child=Process.Start(info)??throw new IOException("Git");
        child.StandardInput.Close();
        var errors=child.StandardError.ReadToEndAsync();
        using var data=new MemoryStream();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var buffer=new byte[65536];
            while(true)
            {
                int n=child.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(),timeout.Token).AsTask().GetAwaiter().GetResult();
                if(n==0) break;
                if(data.Length+n>limit) throw new IOException(Lang.Text("Git 출력이 너무 큽니다. 범위를 줄이세요.","Git output too large. Narrow the scope."));
                data.Write(buffer,0,n);
            }
            child.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch(OperationCanceledException) { throw new IOException(Lang.Text("Git 응답 시간 초과","Git timed out.")); }
        finally { if(!child.HasExited) child.Kill(true); }
        var error=errors.GetAwaiter().GetResult().Trim();
        if(child.ExitCode==0) return data.ToArray();
        if(child.ExitCode==allowed) return [];
        throw new IOException($"git {args[0]} ({child.ExitCode}) "+error[..Math.Min(1000,error.Length)]);
    }

    string Text(params string[] args)=>Utf8.GetString(Run(args)).TrimEnd('\r','\n');
    internal static string ObjectId(string id)=>Regex.IsMatch(id,@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z")
        ?id:throw new ArgumentException(Lang.Text("전체 Git 객체 ID가 필요합니다.","A full Git object ID is required."));

    internal string Head()
    {
        var hash=Utf8.GetString(Run(["rev-parse","--verify","--quiet","HEAD^{commit}"],1)).Trim();
        if(hash.Length>0) return ObjectId(hash);
        var reference=Text("symbolic-ref","HEAD");
        if(!reference.StartsWith("refs/heads/",StringComparison.Ordinal) || Text("for-each-ref","--format=%(refname)",reference).Length!=0)
            throw new IOException("Invalid Git HEAD");
        return Unborn;
    }
    internal string? Branch()
    {
        var name=Utf8.GetString(Run(["symbolic-ref","--quiet","--short","HEAD"],1)).TrimEnd('\r','\n');
        return name==""?null:name;
    }
    internal byte[] Content(string oid,int limit)=>Run(["cat-file","blob",ObjectId(oid)],limit:limit);
    internal bool Ignored(string path)=>Run(["check-ignore","--",path],1).Length>0;
    internal string Index(string path)=>Text("ls-files","-s","-z","--",path);

    internal string FileState(string path)
    {
        var head=Head();
        var committed=head==Unborn?"":Text("ls-tree","-z",head,"--",path);
        return committed+"\0"+Index(path);
    }

    internal Dictionary<string,Blob> Tree(string commit,Func<string,bool> include)
    {
        Dictionary<string,Blob> files=new(StringComparer.Ordinal);
        if(commit==Unborn) return files;
        foreach(var record in Text("ls-tree","-rlz",ObjectId(commit)).Split('\0',StringSplitOptions.RemoveEmptyEntries))
        {
            var tab=record.IndexOf('\t');
            var fields=record[..tab].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var path=record[(tab+1)..];
            if(fields[0] is not ("100644" or "100755") || !include(path)) continue;
            string oid=ObjectId(fields[2]);
            files.Add(path,new(oid,long.Parse(fields[3]),oid));
        }
        return files;
    }

    internal record Entry(string Code,string IndexId,bool Conflict);
    internal Dictionary<string,Entry> Status(params string[] paths)
    {
        Dictionary<string,Entry> changed=new(StringComparer.Ordinal);
        var result=Text(["status","--porcelain=v2","-z","--no-renames","--untracked-files=all","--ignore-submodules=all","--",..paths]);
        foreach(var row in result.Split('\0',StringSplitOptions.RemoveEmptyEntries))
        {
            if(row.StartsWith("? "))
            {
                // A staged deletion followed by recreation yields two records for one path.
                var path=row[2..];
                changed[path]=changed.TryGetValue(path,out var prior) && prior.Code=="D."
                    ?prior with {Code="D?"}:new("??","",false);
                continue;
            }
            bool conflict=row[0]=='u';
            if(!conflict && row[0]!='1') throw new IOException("Unexpected Git status record");
            var fields=row.Split(' ',conflict?11:9);
            if(fields[2][0]=='S' || fields[5] is "120000" or "160000") continue;
            var code=fields[1];
            if(code=="D." && changed.GetValueOrDefault(fields[^1])?.Code=="??") code="D?";
            changed[fields[^1]]=new(code,string.Join(' ',fields[3..^1]),conflict);
        }
        return changed;
    }

    internal string Patch(bool staged,string[] paths)
    {
        if(paths.Length==0) return "";
        string[] options=staged?["--cached"]:[];
        return Text(["diff","--no-ext-diff","--no-textconv","--no-renames","--no-color",..options,"--",..paths]);
    }

    internal object[] History(string? path,int limit)
    {
        if(limit is <1 or >500) throw new ArgumentException("--limit 1..500");
        if(Head()==Unborn) return [];
        string[] paths=path==null?[]:[path];
        var fields=Text(["log","--no-decorate","--no-color","-z","--encoding=UTF-8","--format=%H%x00%aI%x00%an%x00%s",
            "-n",limit.ToString(),"HEAD","--",..paths]).Split('\0');
        List<object> entries=[];
        for(int i=0;i+3<fields.Length;i+=4)
            entries.Add(new {commit=ObjectId(fields[i]),date=fields[i+1],author=fields[i+2],message=fields[i+3]});
        return entries.ToArray();
    }
}

