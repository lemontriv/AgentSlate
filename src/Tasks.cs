using System.Text;
record HandoffState(bool Released,string? Hash,string? Receiver=null);
record WorkTask(string Baseline,DateTimeOffset Started,DateTimeOffset Updated,
    Dictionary<string,string> Owners,string? Reviewed=null,Dictionary<string,string>? Extensions=null,
    Dictionary<string,HandoffState>? Handoffs=null,HashSet<string>? Unreviewed=null,string? CheckoutThread=null,
    Dictionary<string,string>? AtomicPolicies=null,Dictionary<string,AtomicNotice>? AtomicEdits=null,
    Dictionary<string,string>? BriefReviews=null,
    Dictionary<string,AtomicNotice[]>? EditHistory=null,Dictionary<string,string>? PartialReviews=null,TaskProgress? Progress=null,Guid? CoordinationId=null,
    BuildReport? Build=null)
{
    public string Policy(string path)=>CheckoutPolicy.ExclusiveFile(path)?"exclusive":AtomicPolicies?.GetValueOrDefault(path)??"key-required";
    public bool Released(string path)=>Handoffs?.GetValueOrDefault(path)?.Released==true;
}
record StrictConflict(object Output);

sealed partial class Store
{
    public object TaskCommand(string action,string input,string[] args,bool gui=false)
    {
        using var gate=Gate(action is "brief" or "json-check");
        string name=input.Trim();
        if(name.Length is 0 or >80 || name.Any(char.IsControl)) throw new ArgumentException(Lang.Text("작업 이름 오류","Invalid task name"));
        var head=At(Head());
        var settings=Load();
        name=settings.Groups.FirstOrDefault(g=>g.Equals(name,StringComparison.OrdinalIgnoreCase))??name;
        var task=settings.Tasks.GetValueOrDefault(name);
        if(action=="close")
        {
            if(task==null || task.CheckoutThread!=CheckoutThread)
                throw new CliConflict(Lang.Text("담당 세션에서 작업을 종료하세요.","Close a task in its owning session."));
            if(args is not ["--expected-head",var expected]) throw new ArgumentException("task close NAME --expected-head HEAD");
            CheckHead(expected,head.Revision);
            if(task.Build?.State is "hold" or "running")
                throw new CliConflict(Lang.Text("빌드 보류를 해제하거나 빌드를 종료하세요.","Clear the build hold or finish the build first."));
            if(task.CoordinationId is Guid actor && settings.Requests.Any(r=>r.Open && (r.From==actor || r.To==actor)))
                throw new CliConflict(Lang.Text("열린 요청을 먼저 처리하세요.","Resolve open requests first."));
            ChangeGroup(settings,name,"");
            CheckHead(expected,Head());
            pendingStore.Save(settings);
            return new {name,closed=true,head=head.Revision};
        }
        if(action=="handoff") return Handoff(name,args,head,settings);
        if(action is "clear-stale" or "json-check")
        {
            if(task==null) throw new CliConflict(Lang.Text("활성 작업이 없습니다.","No active task."));
            if(action=="clear-stale") return ClearStale(name,task,args,head,settings);
            return CheckJson(task,args,head);
        }
        bool reused=settings.Groups.Contains(name);
        bool resumed=task!=null;
        string? proof=null;
        bool full=false,partialReview=false;
        if(action=="brief")
        {
            if(args is [..var files,"--ack",var ack]) { proof=ack; args=files; }
            else if(args is [..var targets,"--full"]) { full=true; args=targets; }
            if(!full && args is [..var subset,"--partial"])
            {
                if(CheckoutThread==null || task?.CheckoutThread!=CheckoutThread)
                    throw new CliConflict(Lang.Text("부분 검토는 담당 대화에서 실행하세요.","Partial review requires the owning session."));
                partialReview=full=true;
                args=subset;
            }
            if(task==null || args.Length==0 || args.Any(a=>a.StartsWith('-')))
                throw new ArgumentException("review brief NAME FILE... [--full | --ack HASH | --partial [--ack HASH]]");
        }
        if(action=="checkpoint")
        {
            if(args is not ["--fingerprint",var hash]) throw new ArgumentException("task checkpoint NAME --fingerprint HASH");
            proof=hash;
            args=[];
        }
        if(action is not ("start" or "begin" or "resume" or "check" or "conflicts" or "checkpoint" or "adopt" or "extend" or "finish" or "review" or "brief"))
            throw new ArgumentException("task --help");
        var opts=new Options(action is "check" or "conflicts"?"task-check":action=="review"?"task-review":action,args);
        if(opts.AllowAtomic.Count>0)
        {
            if(task!=null && task.CheckoutThread!=CheckoutThread) throw new CliConflict(Lang.Text("담당 작업에서 공유를 설정하세요.","Set sharing from the owning task."));
            foreach(string file in opts.AllowAtomic)
            {
                string path=Relative(file);
                AtomicFile(path);
                CheckoutPolicy.RequireShareable(path);
                if(CheckoutOwner(settings,path) is string other && other!=name)
                    throw new CliConflict(Lang.Text("다른 작업이 담당합니다: ","Owned by another task: ")+path);
            }
        }
        var explicitFiles=opts.Paths.ToHashSet();
        opts.Paths.AddRange(opts.InspectOnly.Where(p=>!explicitFiles.Contains(p)));
        if(opts.Group!=null || opts.Extensions!=null || opts.Generated || opts.Since!=null || opts.ExpectedCl!=null ||
            opts.Fields!=null || opts.Compact)
            throw new ArgumentException(Lang.Text("작업 범위는 파일 또는 --path, --exclude-path로 지정하세요.","Specify task scope with files, --path or --exclude-path."));
        CheckHead(opts.ExpectedHead,head.Revision);
        var now=DateTimeOffset.UtcNow;
        if(action is "begin" or "review" or "finish" && !opts.Scoped)
            throw new ArgumentException(Lang.Text("명시적인 작업 범위가 필요합니다.","Explicit task scope required."));
        if(action=="adopt")
        {
            if(task!=null || !reused || opts.Adopt==null || opts.Scoped || opts.Excluded.Count>0)
                throw new ArgumentException(Lang.Text("기존 CL에 task adopt NAME --baseline ID를 사용하세요.","Use task adopt NAME --baseline ID for an existing CL."));
            var saved=Read<ReviewPoint>(ReviewPath(opts.Adopt));
            if(saved.Scope==null || saved.Name!=opts.Adopt || settings.Tasks.Values.Any(t=>t.Baseline==saved.Name))
                throw new CliConflict(Lang.Text("범위 없는 기준점 또는 사용 중인 기준점입니다.","Baseline lacks scope or is already in use."));
            var original=At(saved.Revision);
            opts.Restrict(saved.Scope);
            // A legacy review did not record ownership. Never assume its edits belong to this task.
            var unknown=original.Files.Keys.Union(saved.Files.Keys)
                .Where(p=>opts.Contains(p) && !opts.Excludes(p) && original.Files.GetValueOrDefault(p)?.Hash!=saved.Files.GetValueOrDefault(p)?.Hash)
                .ToDictionary(p=>p,_=>"");
            task=new(saved.Name,saved.Created,now,unknown);
        }
        if(task==null)
        {
            if(action=="check" && reused && opts.Paths.Count>0 && opts.Roots.Count==0 && opts.Excluded.Count==0)
                return CheckInactiveCl(name,settings,head,opts);
            if(action is not ("start" or "begin") || !opts.Scoped) throw new ArgumentException(Lang.Text("새 작업은 task begin NAME FILE... 또는 --path DIR로 시작하세요.","Start a new task with task begin NAME FILE... or --path DIR."));
            opts.Save="task-"+Guid.NewGuid().ToString("N");
            var initial=Scan(head,head.Files,opts,settings);
            SavePoint(opts.Save,head,initial,opts);
            var owners=initial.ToDictionary(f=>f.Path,f=>settings.Assigned.GetValueOrDefault(f.Path,""));
            task=new(opts.Save,now,now,owners);
            if(!settings.Groups.Contains(name)) settings.Groups.Add(name);
        }
        var point=Read<ReviewPoint>(ReviewPath(task.Baseline));
        if(point.Scope==null) throw new IOException(Lang.Text("작업 범위 누락","Missing task scope"));
        if(action=="extend") return ExtendTask(name,task,settings,head,point,opts);
        opts.Restrict(point.Scope,action=="begin");
        if(opts.Paths.Any(opts.Excludes)) throw new CliConflict(Lang.Text("작업에서 제외된 파일입니다.","File excluded from task."));
        var released=task.Handoffs?.Where(p=>p.Value.Released && opts.Contains(p.Key) && !opts.Excludes(p.Key))
            .Select(p=>p.Key).ToArray()??[];
        var reassigned=released.Where(p=>settings.Assigned.GetValueOrDefault(p)==name).ToHashSet();
        if(reassigned.Count>0 && action is "checkpoint" or "review")
            throw new CliConflict(Resolution("reassigned")+"\n"+string.Join("\n",reassigned.Order(StringComparer.Ordinal)));
        bool checking=action is "check" or "conflicts" or "finish";
        if(!checking && action is not ("resume" or "checkpoint"))
        {
            var blocked=opts.Paths.Where(task.Released).Distinct().Select(path=>{
                var owner=settings.Assigned.GetValueOrDefault(path);
                var receiver=task.Handoffs![path].Receiver??RecordedReceiver(settings,name,path,task);
                var current=owner==receiver?"":(Lang.English ? $" (current assignment: {owner??"none"})" : $" (현재 배정: {owner??"없음"})");
                return $"{path} → {receiver??Lang.Text("수신 작업 미상","unknown receiving task")}{current}";
            }).ToArray();
            if(blocked.Length>0)
                throw new CliConflict(Lang.Text("인계한 파일을 제외하고 다시 실행하세요. task find로 현재 배정을 확인하세요.\n","Exclude handed-off files and retry. Check assignments with task find.\n")+string.Join("\n",blocked));
        }
        opts.Since=task.Baseline;
        if(checking) opts.Excluded.UnionWith(released.Except(reassigned));
        else if(action is not ("start" or "resume")) opts.Excluded.UnionWith(released);
        if(action=="review") return ReviewTask(head,point,opts,settings);
        if(action is "start" or "resume" or "begin" or "adopt")
        {
            if(action!="begin" && resumed && args.Length>0 && (!opts.Roots.ToHashSet().SetEquals(point.Scope.Roots) ||
                !opts.Paths.ToHashSet().SetEquals(point.Scope.Paths) || !opts.Excluded.SetEquals(point.Scope.Excluded)))
                throw new CliConflict(Lang.Text("기존 범위와 다릅니다. task resume NAME으로 저장된 범위를 확인하세요.","Scope differs. Check the saved scope with task resume NAME."));
            var pendingFiles=action=="begin"?Scan(head,head.Files,opts,settings):[];
            if(opts.AllowAtomic.Count>0 || (!resumed && settings.AtomicDefaults.Count>0))
            {
                var policies=new Dictionary<string,string>(task.AtomicPolicies??[]);
                if(!resumed) CheckoutPolicy.ApplyDefaults(task,settings,point.Files.Keys,policies);
                foreach(var path in opts.AllowAtomic)
                {
                    if(policies.GetValueOrDefault(path)=="exclusive")
                        throw new CliConflict(Lang.Text("먼저 optimistic policy로 독점을 해제하세요: ","Remove exclusive access with optimistic policy first: ")+path);
                    policies[path]="allow-atomic";
                    settings.AtomicKeys.Remove(path);
                }
                task=task with {AtomicPolicies=policies};
            }
            opts.Excluded.UnionWith(released);
            var hashes=pendingFiles.ToDictionary(f=>f.Path,f=>f.Hash);
            var targets=action=="begin"?hashes.Keys.Union(opts.Paths).ToArray():[];
            settings.Tasks[name]=task with {Updated=now,CheckoutThread=task.CheckoutThread??CheckoutThread};
            var scopes=targets.Length==0?null:ActiveScopes(settings);
            pendingStore.Save(settings);
            bool canProgress=settings.Tasks[name].CheckoutThread==CheckoutThread;
            return new {canProgress,progressHint=canProgress?null:Lang.Text("담당 대화에서 task progress를 실행하세요.","Run task progress in the owning session."),
                name,cl=name,resumed,task.Started,updated=now,mail=MailCounts(settings,task),startHead=point.Revision,head=head.Revision,
                task.Baseline,reused,scope=new ReviewScope(opts.Roots.ToArray(),opts.Paths.ToArray(),opts.Excluded.ToArray()),
                preexisting=task.Owners.Count,pending=pendingFiles.Length,truncated=opts.Limit<targets.Length,
                files=targets.Take(opts.Limit??targets.Length).Select(path=>new {path,changed=hashes.ContainsKey(path),
                    hash=hashes.GetValueOrDefault(path,head.Files.GetValueOrDefault(path)?.Hash),owner=settings.Assigned.GetValueOrDefault(path,""),
                    assigned=settings.Assigned.GetValueOrDefault(path),editOwner=EditOwner(settings,scopes!,path),
                    policy=task.Policy(path)}).ToArray()};
        }
        var baseline=At(point.Revision);
        var partialPoints=new Dictionary<string,ReviewPoint>();
        var recent=task.Reviewed==null?null:Read<ReviewPoint>(ReviewPath(task.Reviewed));
        var selected=Scan(head,head.Files,opts,settings);
        var current=selected.ToDictionary(f=>f.Path);
        var peers=new Dictionary<string,Options>();
        foreach(var (peer,active) in settings.Tasks)
        {
            if(peer==name) continue;
            var scope=Read<ReviewPoint>(ReviewPath(active.Baseline)).Scope;
            if(scope==null) continue;
            var other=new Options("status",[]);
            other.Restrict(scope);
            if(active.Handoffs!=null) other.Excluded.UnionWith(active.Handoffs.Where(p=>p.Value.Released).Select(p=>p.Key));
            peers.Add(peer,other);
        }
        var changedInHistory=new HashSet<string>();
        var extensions=new Dictionary<string,Snapshot>();
        foreach(var path in baseline.Files.Keys.Union(head.Files.Keys).Union(task.Extensions?.Keys.AsEnumerable()??[]))
        {
            if(!opts.Contains(path) || opts.Excludes(path)) continue;
            var origin=baseline;
            if(task.Extensions?.TryGetValue(path,out var added)==true)
            {
                if(!extensions.TryGetValue(added,out origin!)) extensions[added]=origin=At(added);
            }
            if(origin.Files.GetValueOrDefault(path)!=head.Files.GetValueOrDefault(path)) changedInHistory.Add(path);
        }
        var briefWarnings=new Dictionary<string,string>();
        var rows=new List<object>();
        var issues=new List<object>();
        var claimed=new List<string>();
        var before=ClImage.From(settings);
        var hints=new HashSet<string>();
        int unassignedOnly=0,missing=0,foreign=0,commits=0,ready=0,conflicts=0;
        foreach(string path in current.Keys.Union(changedInHistory).Union(task.Owners.Keys)
            .Union(action=="brief"?opts.Paths:Enumerable.Empty<string>())
            .Union(task.PartialReviews?.Keys.AsEnumerable()??[])
            .Union(recent?.Files.Keys.AsEnumerable()??[]).Union(settings.Assigned.Where(x=>x.Value==name).Select(x=>x.Key))
            .Where(p=>opts.Contains(p) && !opts.Excludes(p)).Order(StringComparer.Ordinal))
        {
            var owner=settings.Assigned.GetValueOrDefault(path,"");
            bool pending=current.TryGetValue(path,out var change);
            if(reassigned.Contains(path))
            {
                conflicts++;
                hints.Add("reassigned");
                issues.Add(new {path,owner,assigned=owner,editOwner=(string?)null,finishCandidate=false,
                    pending,changed=(bool?)null,reasons=new[]{"reassigned"},
                    receiver=task.Handoffs![path].Receiver??RecordedReceiver(settings,name,path,task),
                    overlap=(string?)null,sharedWith=Array.Empty<string>()});
                continue;
            }
            var hash=pending?change!.Hash:head.Files.GetValueOrDefault(path)?.Hash;
            var initial=point.Files.GetValueOrDefault(path);
            var prior=task.Extensions!=null && task.Extensions.TryGetValue(path,out var addedAt)
                ?extensions[addedAt].Files.GetValueOrDefault(path):baseline.Files.GetValueOrDefault(path);
            var reviewPoint=recent;
            var reviewed=reviewPoint?.Files.GetValueOrDefault(path);
            bool changed=hash!=initial?.Hash;
            bool committed=changedInHistory.Contains(path);
            bool tracked=recent!=null && task.Unreviewed?.Contains(path)!=true;
            if(task.PartialReviews?.TryGetValue(path,out var id)==true)
            {
                if(!partialPoints.TryGetValue(id,out var saved))
                    partialPoints[id]=saved=Read<ReviewPoint>(ReviewPath(id));
                if(saved.Name!=id || saved.Scope?.Paths.Contains(path)!=true)
                    throw new IOException(Lang.Text("부분 검토 기준 오류: ","Invalid partial review baseline: ")+path);
                reviewPoint=saved;
                reviewed=saved.Files.GetValueOrDefault(path);
                tracked=true;
            }
            bool sinceReview=tracked && (hash!=reviewed?.Hash || (change?.IndexId??"")!=(reviewed?.IndexId??reviewPoint?.Deleted.GetValueOrDefault(path)??""));
            if(action!="brief" && !pending && !committed && !changed && !sinceReview && owner=="") continue;
            var reasons=new List<string>();
            var sharedWith=peers.Where(p=>p.Value.Contains(path) && !p.Value.Excludes(path)).Select(p=>p.Key).ToArray();
            if((pending || action=="brief") && sharedWith.Length>0) reasons.Add("shared-scope");
            if(committed) { commits++;reasons.Add("git-head-changed"); }
            if(change?.Conflicted==true) reasons.Add("git-conflict");
            if(owner!="" && owner!=name) { foreign++;reasons.Add("other-cl"); }
            if(!pending && owner==name) reasons.Add("stale-assignment");
            var accepted=task.Handoffs?.GetValueOrDefault(path);
            if(task.Owners.TryGetValue(path,out var original) && original!=name &&
                !(accepted is {Released:false} && accepted.Hash==hash && owner==name)) reasons.Add("preexisting");
            if(sinceReview && !partialReview) reasons.Add("changed-since-review");
            if(partialReview && (!pending || owner!=name)) reasons.Add("not-owned-change");
            if(!pending && changed && !committed) reasons.Add("reverted-in-workspace");
            bool finishCandidate=pending && owner=="" && explicitFiles.Contains(path) && changed && reasons.Count==0;
            if(pending && owner=="")
            {
                if(action=="finish" && finishCandidate)
                {
                    settings.Assigned[path]=owner=name;
                    claimed.Add(path);
                }
                else { missing++; reasons.Add("unassigned"); }
            }
            if(reasons is ["unassigned"]) unassignedOnly++;
            if(action=="brief" && reasons.Count>0)
                briefWarnings[path]=string.Join(",",reasons)+(sharedWith.Length==0?"":" peers="+string.Join(",",sharedWith));
            if(action=="brief") continue;
            string? overlap=null;
            if(changed && (initial?.Hash!=prior?.Hash || committed || sinceReview))
            {
                var basis=sinceReview?reviewed:initial;
                var other=committed?head.Files.GetValueOrDefault(path):prior;
                overlap=Overlap(path,basis,other,hash);
            }
            if(reasons.Count==0 && pending && owner==name) ready++;
            var reviewState=action=="checkpoint"?"matched":!tracked?"unreviewed":sinceReview?"changed":"matched";
            var row=new {path,owner,pending,changed,reasons,overlap,sharedWith,reviewState,
                assigned=settings.Assigned.GetValueOrDefault(path),finishCandidate,
                editOwner=sharedWith.Length==0 && !task.Released(path) && (owner=="" || owner==name)?name:null,
                handoffComparison=accepted is {Released:false} && reasons.Contains("preexisting")
                    ?new {acceptedHash=accepted.Hash,currentHash=hash}:null,
                reviewSource=action!="checkpoint" && task.PartialReviews?.ContainsKey(path)==true?"partial":
                    tracked || action=="checkpoint"?"full":"none",
                needsReview=reviewState!="matched",needsResolution=reasons.Count>0};
            if(reasons.Count>0)
            {
                conflicts++;
                issues.Add(row);
                hints.UnionWith(reasons);
            }
            else if(action!="conflicts" && !opts.OnlyConflicts) rows.Add(row);
        }
        if(action=="brief")
        {
            var version=pendingStore.Version();
            gate.Dispose();
            return Brief(name,task,settings,head,point,opts,selected,briefWarnings,unassignedOnly,foreign,proof,full,version,partialReview);
        }
        if(claimed.Count>0)
        {
            if(!Scan(head,head.Files,opts,settings).SequenceEqual(selected)) throw new CliConflict(Lang.Text("배정 중 파일 변경","File changed during assignment"));
            RecordEvent(settings,"cl claim",head.Revision,claimed.ToArray(),before:before,detail:name);
        }
        if(action=="checkpoint")
        {
            if(gui && conflicts!=0) throw new CliConflict(Lang.Text("작업 상태를 다시 검사하세요.","Check task state again."));
            if(selected.Any(f=>f.Conflicted)) throw new CliConflict("Git conflict");
            if(proof!=Fingerprint(head.Revision,selected)) throw new CliConflict(Lang.Text("작업 검토 지문 불일치","Task review fingerprint mismatch"));
            opts.Save="checkpoint-"+Guid.NewGuid().ToString("N");
            SavePoint(opts.Save,head,selected,opts);
            task=task with {Reviewed=opts.Save,Unreviewed=null,PartialReviews=null};
        }
        CheckHead(head.Revision,Head());
        settings.Tasks[name]=task with {Updated=now};
        pendingStore.Save(settings);
        int count=issues.Count+rows.Count,limit=opts.Summary?0:opts.Limit??count;
        var result=new {name,canClose=task.CheckoutThread==CheckoutThread,task.Started,updated=now,mail=MailCounts(settings,task),startHead=point.Revision,head=head.Revision,task.Baseline,task.Reviewed,
            partialCheckpoint=task.Unreviewed is {Count:>0} || task.PartialReviews is {Count:>0},
            checkpointProof=gui && !opts.Summary && conflicts==0 && selected.Length>0 && opts.Limit==null ? Fingerprint(head.Revision,selected):null,
            pending=selected.Length,missing,unassignedOnly,foreign,commits,ready,conflicts,ok=conflicts==0,
            claimed=claimed.Count,released=released.Length-reassigned.Count,reassigned=reassigned.Count,
            hiddenConflicts=Math.Max(0,conflicts-limit),guidance=hints.ToDictionary(k=>k,Resolution),
            summaryOnly=opts.Summary,truncated=!opts.Summary && limit<count,
            files=opts.Summary?null:issues.Concat(rows).Take(limit)};
        return opts.Strict && conflicts>0?new StrictConflict(result):result;
    }

    // Project both edit scripts onto line positions of the common base, including insertion gaps.
    string Overlap(string path,Blob? basis,Blob? other,string? hash)
    {
        if(basis==null || other==null || hash==null) return "file";
        try
        {
            var original=Lines(ReadText(basis));
            HashSet<int> Touched(string text)
            {
                HashSet<int> touched=[];
                int i=0;
                foreach(var line in Edits(original,Lines(text)))
                {
                    if(line.Op!=' ') touched.Add(2*i+(line.Op=='-'?1:0));
                    if(line.Op!='+') i++;
                }
                return touched;
            }
            var left=Touched(ReadText(other));
            var right=Touched(Text(Source(path)));
            return left.Overlaps(right)?"lines":"separate";
        }
        catch(Exception e) when(e is InvalidDataException or DecoderFallbackException) {return "file";}
    }
}

