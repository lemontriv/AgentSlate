using static ThreeWayMerge;
using static AtomicSwap;

sealed partial class Store
{
    // Call under Gate. Never acquire a persistent task or change a CL.
    string AtomicFile(string path)
    {
        if(CheckoutPolicy.ExclusiveFile(path)) throw new CliConflict(Lang.Text("담당자 전용 파일: ","Owner-only file: ")+path);
        if(Lookup(path,true,true) is not FileInfo file)
            throw new FileNotFoundException(Lang.Text("기존 파일의 정확한 경로를 지정하세요: ","Specify the exact path of an existing file: ")+path);
        RequireEditable(path);
        bool trackedAgent=path.StartsWith(".agents/",StringComparison.OrdinalIgnoreCase) && At(Head()).Files.ContainsKey(path);
        if(!new IgnoreRules(Root).Includes(path,trackedAgent))
            throw new ExcludedPathException(path);
        if(file.IsReadOnly) throw new UnauthorizedAccessException(Lang.Text("읽기 전용 파일: ","Read-only file: ")+path);
        return file.FullName;
    }

    // Bind Slate-created copies to one file and its review boundary. Unrelated commits
    // and extensions of the same task do not change this file's identity.
    string EditStamp(string path,string hash,Settings state,string? owner,Snapshot head)
    {
        var task=owner==null?null:state.Tasks[owner];
        return HashText(System.Text.Json.JsonSerializer.Serialize(new {
            Root,path,hash,owner,index=git.Index(path),started=task?.Started,assigned=state.Assigned.GetValueOrDefault(path),
            revision=head.Files.GetValueOrDefault(path)?.Revision,policy=task?.Policy(path)
        },Json))[..32];
    }

    public object PrepareMany(string[] files)
    {
        if(files.Length==0 || files.Any(f=>f.StartsWith('-')) || files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new ArgumentException(Lang.Text("중복 없이 파일 경로만 지정하세요. 키가 필요하면 개별 prepare를 사용하세요.","Specify unique file paths only. Run prepare separately for each file that needs a key."));
        var rows=new List<object>();
        int failed=0;
        foreach(var file in files)
        {
            try { rows.Add(AtomicCheck(file,true,false,true)); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
            {
                failed++;
                rows.Add(new {path=file,error=e.Message});
            }
        }
        var result=new {failed,files=rows};
        return failed==0?result:new StrictConflict(result);
    }

    public object AtomicCheck(string input,bool copy,bool keyed=false,bool edit=false)
    {
        var path=Relative(input);
        var digest=keyed?ReadAtomicKey():null;
        FileStream source;
        string? owner;
        Settings state;
        Snapshot head;
        using(Gate(true))
        {
            var target=AtomicTarget(path,digest,out state,out owner);
            head=At(Head());
            source=File.Open(target,FileMode.Open,FileAccess.Read,FileShare.Read);
        }
        using(source)
        {
            var hash=AtomicSwap.Digest(source);
            var assigned=state.Assigned.GetValueOrDefault(path);
            string? diff=null;
            if(edit)
            {
                var current=AtomicText(source);
                var prior=head.Files.GetValueOrDefault(path);
                if(git.Status(path).ContainsKey(path))
                {
                    if(prior?.Size>AtomicTextLimit) throw new CliConflict(Lang.Text("Git 기준본이 1 MiB를 초과합니다.","The Git file exceeds 1 MiB."));
                    var original=prior==null?"":ReadText(prior);
                    diff=original==current?Lang.Text("줄 변경 없음: 파일 추가 또는 인코딩 변경 확인 필요","No line changes. Check for a new file or a change in encoding."):
                        Unified(path,prior==null?"added":"modified",Edits(Lines(original),Lines(current)),0);
                }
            }
            string? prepared=null,baseline=null;
            if(copy)
            {
                var stamp=EditStamp(path,hash,state,owner,head);
                try
                {
                    prepared=Plain(Path.Combine(Path.GetTempPath(),$"Slate-{Guid.NewGuid():N}-{stamp}{Path.GetExtension(path)}"));
                    CopySnapshot(source,prepared);
                    if(source.Length<=AtomicTextLimit)
                    {
                        baseline=prepared+".base";
                        try { CopySnapshot(source,baseline); }
                        catch { File.Delete(prepared); throw; }
                    }
                }
                catch(UnauthorizedAccessException ex)
                {
                    throw new UnauthorizedAccessException(Lang.Text("임시 편집 사본 생성 실패: 사용자 TEMP 상위 경로 확인 권한과 TEMP 안의 Slate-* 준비본·기준본 생성, 쓰기 및 정리 권한이 필요합니다.","Cannot create an edit copy. Allow access to parent paths of TEMP and creation, writing and cleanup of Slate-* copies and baselines in TEMP."),ex);
                }
            }
            if(prepared!=null) EditCleanup.Register(prepared,hash,baseline!=null);
            if(edit) return new {path,owner,assigned,prepared,baseline,hash,diff};
            return new {path,hash,prepared,baseline,owner,assigned};
        }
    }

    static void CopySnapshot(Stream source,string path)
    {
        source.Position=0;
        var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try { using(output) source.CopyTo(output); }
        catch { File.Delete(path); throw; }
    }

    static string SharedRanges(List<Line> lines)
    {
        var ranges=new List<string>();
        int shift=0;
        foreach(var edit in AtomicChanges(lines))
        {
            if(ranges.Count==8) { ranges.Add("..."); break; }
            int removed=edit.End-edit.Start,added=Lines(edit.Text).Length;
            ranges.Add($"-{edit.Start+(removed==0?0:1)},{removed} +{edit.Start+shift+(added==0?0:1)},{added}");
            shift+=added-removed;
        }
        return string.Join(" ",ranges);
    }

    public object AtomicApply(string input,string? expected,string prepared,bool keyed=false,bool edit=false,string? authorTask=null)
    {
        var path=Relative(input);
        var digest=keyed?ReadAtomicKey():null;
        var target=Source(path);
        prepared=Plain(prepared);
        var baseline=prepared+".base";
        var name=Path.GetFileNameWithoutExtension(prepared);
        bool generated=name.Length>=38 && name.StartsWith("Slate-",StringComparison.Ordinal) &&
            Guid.TryParseExact(name.AsSpan(6,32),"N",out _) &&
            Path.GetDirectoryName(prepared)!.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase);
        bool hasBaseline=generated && File.Exists(baseline);
        if(edit && !hasBaseline) throw new CliConflict(Lang.Text("optimistic prepare로 준비한 원본과 기준본이 필요합니다.","Use the source and baseline from optimistic prepare."));
        if(expected==null && edit) expected=HashFile(baseline);
        if(expected==null || expected.Length!=64 || !expected.All(Uri.IsHexDigit)) throw new ArgumentException(Lang.Text("SHA256 해시를 지정하세요.","Specify a SHA256 hash."));
        expected=expected.ToUpperInvariant();
        void Validate(Settings state,string? owner)
        {
            if(authorTask!=null && (owner==null || CheckoutThread==null ||
                !state.Tasks.TryGetValue(authorTask,out var author) || author.CheckoutThread!=CheckoutThread))
                throw new CliConflict(Lang.Text("담당 파일과 현재 대화의 활성 작업을 확인하세요.","Check the assigned file and the active task in this session."));
            if(generated && !name.EndsWith("-"+EditStamp(path,expected,state,owner,At(Head())),StringComparison.Ordinal))
                throw new CliConflict(Lang.Text("준비본의 대상, 시작 해시, 배정 또는 Git 상태가 달라졌습니다. 다시 준비하세요.","Target, initial hash, assignment or Git state changed. Prepare again."));
        }
        using(Gate(true))
        {
            target=AtomicTarget(path,digest,out var initial,out var owner);
            Validate(initial,owner);
        }
        using var source=File.OpenRead(prepared);
        var staged=Path.Combine(Path.GetDirectoryName(target)!,".slate-"+Guid.NewGuid().ToString("N")+".tmp");
        bool cleanup=false;
        string? applied=null;
        try
        {
            using var output=File.Open(staged,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            cleanup=true;
            string? basis=null,proposed=null;
            if(edit) proposed=AtomicText(source);
            for(int attempt=0;attempt<4;attempt++)
            {
                // Hash, merge, generate the review and flush on the destination volume
                // before taking the repository's writer gate.
                string before;
                string? latest=null;
                using(var snapshot=File.Open(Plain(target),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                {
                    before=AtomicSwap.Digest(snapshot);
                    try { latest=AtomicText(snapshot); }
                    catch(CliConflict) when(!edit && before==expected) {}
                }
                bool merged=before!=expected;
                output.SetLength(0);
                if(merged)
                {
                    if(!hasBaseline) throw new CliConflict(Lang.Text("원본 변경. 다시 검토하세요: ","Source changed. Review again: ")+path);
                    if(basis==null)
                    {
                        using var snapshot=File.OpenRead(Plain(baseline));
                        if(snapshot.Length>AtomicTextLimit || AtomicSwap.Digest(snapshot)!=expected)
                            throw new CliConflict(Lang.Text("검토 기준본 해시 불일치: ","Review baseline hash mismatch: ")+path);
                        basis=AtomicText(snapshot);
                    }
                    proposed??=AtomicText(source);
                    output.Write(AtomicMerge(basis,proposed,latest!));
                }
                else
                {
                    source.Position=0;
                    source.CopyTo(output);
                }
                // Validate the actual candidate after every merge, before locking or spending a key.
                AtomicValidation.Check(path,output);
                output.Flush(true);
                var hash=AtomicSwap.Digest(output);
                var draftHash=generated && merged?AtomicSwap.Digest(source):hash;
                string? ranges=null,diff=null;
                if(hash!=before && latest!=null)
                {
                    try
                    {
                        var lines=Edits(Lines(latest),Lines(AtomicText(output)));
                        ranges=SharedRanges(lines);
                        if(edit) diff=Unified(path,"modified",lines,0);
                    }
                    catch(CliConflict) when(!edit) { ranges="unavailable"; }
                }
                using var gate=Gate();
                target=AtomicTarget(path,digest,out var state,out var owner);
                Validate(state,owner);
                using var current=File.Open(target,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if(AtomicSwap.Digest(current)!=before) continue;
                if(keyed)
                {
                    if(state.AtomicKeys[path].Expires<=DateTimeOffset.UtcNow) throw new CliConflict(Lang.Text("일회용 키 만료","One-time key expired"));
                    state.AtomicKeys.Remove(path);
                    pendingStore.Save(state);
                }
                string? warning=null;
                if(hash!=before)
                {
                    output.Dispose();
                    Install(staged,target,before,hash);
                    cleanup=false;
                    if(owner!=null)
                    {
                        var task=state.Tasks[owner];
                        var edits=new Dictionary<string,AtomicNotice>(task.AtomicEdits??[]);
                        var history=new Dictionary<string,AtomicNotice[]>(task.EditHistory??[]);
                        var prior=edits.GetValueOrDefault(path);
                        var log=history.GetValueOrDefault(path)??(prior==null?[]:[prior]);
                        var actor=CheckoutThread;
                        var author=authorTask??(actor!=null && actor==task.CheckoutThread?owner:null);
                        var notice=new AtomicNotice(before,hash,keyed?"key":"shared",actor,(prior?.Count??0)+1,ranges,author);
                        history[path]=log.Append(notice).TakeLast(32).ToArray();
                        edits[path]=notice;
                        state.Tasks[owner]=task with {AtomicEdits=edits,EditHistory=history};
                        try { pendingStore.Save(state); }
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                        { warning=Lang.Text("교체 완료, 공유 기록 실패. 다시 적용하지 말고 담당자에게 알리세요.","File replaced, but recording the shared edit failed. Do not reapply. Notify the owner."); }
                    }
                }
                var assigned=state.Assigned.GetValueOrDefault(path);
                if(generated) applied=draftHash;
                if(edit) return new {path,changed=hash!=before,merged,owner,assigned,warning,diff};
                return new {path,before,hash,changed=hash!=before,merged,owner,assigned,warning};
            }
            throw new CliConflict(Lang.Text("반복 변경으로 적용 중단: ","Stopped applying after repeated changes: ")+path);
        }
        finally
        {
            if(applied!=null) EditCleanup.Applied(prepared,expected,applied);
            if(cleanup && File.Exists(staged)) File.Delete(staged);
        }
    }
}

