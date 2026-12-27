sealed partial class Store
{
    // Called under TaskCommand's write gate. Immutable review points remain available for comparison.
    object Handoff(string name,string[] args,Snapshot head,Settings state,string? requestStamp=null,
        WorkRequest? request=null,string[]? otherTasks=null)
    {
        var opts=new Options("handoff",args);
        if(opts.DryRun==(opts.Proof!=null) || opts.Paths.Count==0 || opts.Roots.Count!=0 || opts.Excluded.Count!=0 ||
            opts.Group!=null || opts.Fields!=null || opts.Generated || opts.Extensions!=null || opts.Since!=null ||
            opts.ExpectedCl!=null || opts.Compact || opts.Summary || opts.Limit!=null || opts.DryRun && opts.AcceptExisting)
            throw new ArgumentException("task handoff NAME FILE... (--dry-run | --fingerprint HASH [--accept-existing])");
        CheckHead(opts.ExpectedHead,head.Revision);
        if(!state.Tasks.TryGetValue(name,out var target)) throw new CliConflict(Lang.Text("인계받을 작업이 없습니다.","No receiving task."));
        var paths=opts.Paths.ToArray();
        if(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=paths.Length)
            throw new ArgumentException(Lang.Text("중복 경로입니다.","Duplicate path."));
        var scopes=new Dictionary<string,Options>();
        foreach(var (key,task) in state.Tasks)
        {
            var scope=new Options("status",[]);
            scope.Restrict(Read<ReviewPoint>(ReviewPath(task.Baseline)).Scope??throw new IOException(Lang.Text("작업 범위 누락","Missing task scope")));
            scopes.Add(key,scope);
        }
        var selected=Selected(paths,head);
        var files=selected.Select(file=>{
            var path=file.Path;
            var owner=state.Assigned.GetValueOrDefault(path,"");
            var tasks=scopes.Where(p=>p.Value.Contains(path) && !p.Value.Excludes(path) && !state.Tasks[p.Key].Released(path))
                .OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>{
                    var t=state.Tasks[p.Key];
                    return new {name=p.Key,t.Baseline,t.Reviewed,initialOwner=t.Owners.GetValueOrDefault(path),
                        prior=t.Handoffs?.GetValueOrDefault(path)};
                }).ToArray();
            if(scopes[name].Excludes(path)) throw new CliConflict(Lang.Text("대상 작업에서 제외된 파일입니다: ","Excluded from destination task: ")+path);
            if(!tasks.Any(t=>t.name==name))
                throw new CliConflict((Lang.English ? $"Outside active destination scope. Run task extend \"{name}\" \"{path}\" and preview again." : $"대상 작업의 활성 범위에 없습니다. task extend \"{name}\" \"{path}\" 실행 후 다시 미리 보세요."));
            var prior=target.Handoffs?.GetValueOrDefault(path);
            bool requiresReview=target.Owners.TryGetValue(path,out var original) && original!=name &&
                !(owner==name && prior is {Released:false} && prior.Hash==file.Hash);
            if(tasks.Length==1 && !requiresReview && (owner=="" || owner==name))
                throw new CliConflict(Lang.Text("인계할 다른 작업이나 기존 편집이 없습니다: ","No other task or existing edit to hand off: ")+path);
            return new {path,owner,file.Hash,file.IndexId,headHash=head.Files.GetValueOrDefault(path)?.Hash,tasks,requiresReview};
        }).ToArray();
        var fingerprint=requestStamp==null
            ?HashText(System.Text.Json.JsonSerializer.Serialize(new {Root,head.Revision,name,files},Json))
            :HashText(System.Text.Json.JsonSerializer.Serialize(new {Root,requestStamp,name,files},Json));
        if(!opts.DryRun)
        {
            if(opts.Proof!=fingerprint) throw new CliConflict(Lang.Text("인계 대상이 변경되었습니다. 다시 미리 보세요.","Handoff target changed. Preview again."));
            if(files.Any(f=>f.requiresReview) && !opts.AcceptExisting)
                throw new CliConflict(Lang.Text("기존 편집을 검토한 뒤 --accept-existing을 지정하세요.","Review existing edits before using --accept-existing."));
            var before=ClImage.From(state);
            foreach(var file in files)
            {
                foreach(var participant in file.tasks)
                {
                    var task=state.Tasks[participant.name];
                    var changes=new Dictionary<string,HandoffState>(task.Handoffs??[]);
                    changes[file.path]=new(participant.name!=name,file.Hash,participant.name!=name?name:null);
                    state.Tasks[participant.name]=task with {Handoffs=changes,Updated=DateTimeOffset.UtcNow};
                }
                state.Assigned[file.path]=name;
            }
            RecordEvent(state,"task handoff",head.Revision,paths,before:before,detail:name);
            if(!Selected(paths,head).SequenceEqual(selected)) throw new CliConflict(Lang.Text("인계 중 파일이 변경되었습니다.","File changed during handoff."));
            CheckHead(head.Revision,Head());
            pendingStore.Save(state);
        }
        if(request!=null)
            return new {dryRun=opts.DryRun,head=head.Revision,target=name,files,fingerprint,otherTasks,
                requestId=request.Id,status=request.Status,open=request.Open,waiting=request.Open && request.Wait};
        return new {dryRun=opts.DryRun,head=head.Revision,target=name,files,fingerprint};
    }

    static string Resolution(string reason)=>reason switch {
        "reassigned"=>Lang.Text("인계 후 다시 배정된 파일입니다. diff로 현재 편집을 확인하고 task extend NAME FILE...로 새 기준점을 저장한 뒤 다시 검사하세요.","File reassigned after handoff. Review with diff, save a new baseline with task extend NAME FILE..., then check again."),
        "shared-scope"=>Lang.Text("task find로 겹치는 작업을 확인하세요. 소유 작업 합의 후 task handoff NAME FILE... --dry-run으로 미리 보세요.","Check overlaps with task find. Agree on ownership and preview with task handoff NAME FILE... --dry-run."),
        "other-cl"=>Lang.Text("기존 CL 배정을 유지하고 담당 작업의 diff를 확인하세요.","Keep the CL assignment and check the owning task's diff."),
        "unassigned"=>Lang.Text("소유권 확인 후 task finish에 개별 파일을 지정하세요.","Confirm ownership and specify individual files for task finish."),
        "preexisting"=>Lang.Text("시작 상태와 Git HEAD의 차이를 검토하세요. 인계 후 수정했다면 task handoff NAME FILE... --dry-run으로 참여자와 지문을 확인하고 합의한 변경만 --fingerprint HASH --accept-existing으로 다시 인계한 뒤 task check NAME FILE... --strict로 확인하세요.","Check the baseline and the Git HEAD diff. If edited after handoff, check participants and fingerprint with task handoff NAME FILE... --dry-run. Hand off only agreed changes with --fingerprint HASH --accept-existing, then run task check NAME FILE... --strict."),
        "git-head-changed"=>Lang.Text("작업 시작 이후 Git HEAD의 파일이 바뀌었습니다. 새 기준과 변경을 검토하세요.","Review the file against the new Git HEAD."),
        "git-conflict"=>Lang.Text("Git에서 병합 충돌을 먼저 해결하세요.","Resolve merge conflicts in Git first."),
        "changed-since-review"=>Lang.Text("전체 범위를 다시 검토한 뒤 checkpoint를 갱신하세요.","Review the full scope again before updating the checkpoint."),
        "stale-assignment"=>Lang.Text("첫 커밋 전 옮긴 파일이면 기존 경로에서 task clear-stale NAME FILE --dry-run으로 빈 배정만 확인하세요.","If moved before the first commit, preview the stale assignment at the old path with task clear-stale NAME FILE --dry-run."),
        _=>Lang.Text("작업 시작 이후 취소된 변경을 확인하세요.","Check changes canceled since task start.")
    };

    public object TaskList(string action,string[] args)
    {
        var opts=new Options(action=="find"?"task-find":"task-list",args);
        if(opts.ForTask!=null && !opts.ByFile) throw new ArgumentException(Lang.Text("--for-task에는 --by-file이 필요합니다.","--for-task requires --by-file."));
        if(action=="find" && opts.Paths.Count==0 || opts.Roots.Count>0 || opts.Excluded.Count>0 ||
            opts.Group!=null || opts.Extensions!=null || opts.Generated || opts.ExpectedCl!=null || opts.Since!=null ||
            opts.Compact || opts.Fields!=null || opts.Summary) throw new ArgumentException("task list | task find FILE...");
        using var gate=opts.ByFile?Gate(true):null;
        var state=Load();
        var head=Head();
        CheckHead(opts.ExpectedHead,head);
        var paths=opts.Paths.Select(p=>Relative(p)).Distinct().ToArray();
        if(opts.ByFile) return FileAdvice(state,head,paths,opts);
        var rows=new List<object>();
        foreach(var name in state.Groups)
        {
            var task=state.Tasks.GetValueOrDefault(name);
            var scope=new Options("status",[]);
            if(task!=null && paths.Length>0) scope.Restrict(Read<ReviewPoint>(ReviewPath(task.Baseline)).Scope!);
            int assigned=paths.Length==0?state.Assigned.Values.Count(v=>v==name):paths.Count(p=>state.Assigned.GetValueOrDefault(p)==name);
            int matches=paths.Count(p=>scope.Contains(p) && !scope.Excludes(p) && task?.Released(p)!=true);
            if(paths.Length==0 || assigned+matches>0)
                rows.Add(new {name,active=task!=null,assigned,matches,updated=task?.Updated,
                    reviewed=task?.Reviewed!=null && task.Unreviewed==null && task.PartialReviews is not {Count:>0},
                    policy=paths.Length==1 && task!=null && !task.Released(paths[0])?task.Policy(paths[0]):null});
        }
        return new {head,total=rows.Count,truncated=opts.Limit<rows.Count,tasks=rows.Take(opts.Limit??rows.Count)};
    }

    // Follow the sender back through renames. Never infer an earlier transfer from today's owner.
    static string? RecordedReceiver(Settings state,string sender,string path,WorkTask? task=null)
    {
        foreach(var entry in state.Events)
        {
            if(entry.Before is not {} before || entry.After is not {} after) continue;
            if(!after.Groups.Contains(sender)) return null;
            if(!before.Groups.Contains(sender))
            {
                if(entry.Action!="cl rename") return null;
                var old=before.Groups.Except(after.Groups).SingleOrDefault();
                if(old==null) return null;
                sender=old;
            }
            if(!entry.Paths.Contains(path)) continue;
            if(task==null && after.Assigned.GetValueOrDefault(path)==sender) return null;
            if(entry.Action!="task handoff" || entry.Detail is not {} receiver || receiver==sender ||
                after.Assigned.GetValueOrDefault(path)!=receiver) continue;
            if(task==null)
            {
                if(before.Assigned.GetValueOrDefault(path)==sender) return receiver;
            }
            else if(before.Tasks.TryGetValue(sender,out var prior) && prior.Started==task.Started &&
                !prior.Released(path) && after.Tasks.GetValueOrDefault(sender)?.Released(path)==true)
                return receiver;
        }
        return null;
    }

    object CheckInactiveCl(string name,Settings settings,Snapshot head,Options opts)
    {
        var files=opts.Paths.Select(p=>Relative(p)).Distinct().Select(path=>{
            var owner=settings.Assigned.GetValueOrDefault(path,"");
            var receiver=RecordedReceiver(settings,name,path);
            return new {path,owner,receiver,released=receiver!=null && owner!=name};
        }).OrderBy(f=>f.released).ToArray();
        int conflicts=files.Count(f=>!f.released);
        int limit=opts.Summary?0:opts.Limit??files.Length;
        var rows=opts.OnlyConflicts?files.Take(conflicts):files;
        var result=new {name,head=head.Revision,active=false,assignmentOnly=true,ready=0,
            released=files.Length-conflicts,conflicts,ok=conflicts==0,files=rows.Take(limit),
            summaryOnly=opts.Summary,truncated=!opts.Summary && limit<(opts.OnlyConflicts?conflicts:files.Length),
            hiddenConflicts=Math.Max(0,conflicts-limit),
            guidance=Lang.Text("활성 작업이 없어 인계 기록과 현재 배정만 확인했습니다. 기록이 없거나 다시 배정된 파일은 reflog와 task find로 확인하세요.","No active task. Only handoffs and current assignments were checked. For missing records or reassigned files, see reflog and task find.")};
        return opts.Strict && conflicts>0?new StrictConflict(result):result;
    }

    object ClearStale(string name,WorkTask task,string[] args,Snapshot head,Settings state)
    {
        if(args is not ([_, "--dry-run"] or [_, "--fingerprint", _]) || args[0].StartsWith('-'))
            throw new ArgumentException("task clear-stale NAME FILE (--dry-run | --fingerprint HASH)");
        var path=Relative(args[0]);
        var scopes=ActiveScopes(state);
        if(CheckoutThread==null || task.CheckoutThread!=CheckoutThread ||
           ScopeKind(scopes[name],task,path)!="included" || state.Assigned.GetValueOrDefault(path)!=name ||
           CheckoutOwner(state,path,scopes)!=name || task.Owners.ContainsKey(path) ||
           task.Handoffs?.ContainsKey(path)==true || head.Files.Keys.Contains(path,StringComparer.OrdinalIgnoreCase))
            throw new CliConflict(Lang.Text("담당 대화의 단독 배정이며 Git HEAD에 없는 신규 경로만 정리할 수 있습니다.","Only the owning session can clear a sole assignment for a new path absent from Git HEAD."));
        var start=Read<ReviewPoint>(ReviewPath(task.Baseline));
        if(start.Files.Keys.Contains(path,StringComparer.OrdinalIgnoreCase))
            throw new CliConflict(Lang.Text("시작본에 있는 경로입니다.","Path exists in the baseline."));
        void RequireAbsent()
        {
            if(Lookup(path,false,true)!=null) throw new CliConflict(Lang.Text("현재 작업본에 경로가 존재합니다.","Path exists in the working copy."));
        }
        RequireAbsent();
        var fingerprint=HashText(System.Text.Json.JsonSerializer.Serialize(new {
            Root,name,path,head.Revision,task.Baseline,version=pendingStore.Version()},Json));
        bool dryRun=args.Length==2;
        if(!dryRun)
        {
            if(args[2]!=fingerprint) throw new CliConflict(Lang.Text("배정 상태가 변경되었습니다. 다시 미리 보세요.","Assignment changed. Preview again."));
            var before=ClImage.From(state);
            state.Assigned.Remove(path);
            RecordEvent(state,"task clear-stale",head.Revision,[path],before:before,detail:name);
            RequireAbsent();
            pendingStore.Save(state);
        }
        return new {name,path,dryRun,fingerprint,cleared=!dryRun};
    }

    object ExtendTask(string name,WorkTask task,Settings settings,Snapshot head,ReviewPoint point,Options opts)
    {
        if(opts.Paths.Count==0 || opts.Roots.Count!=0 || opts.Excluded.Count!=0)
            throw new ArgumentException("task extend NAME FILE...");
        var scope=new Options("status",[]);
        scope.Restrict(point.Scope!);
        var added=opts.Paths.Select(p=>Relative(p)).Distinct().ToArray();
        var groups=added.GroupBy(p=>ScopeKind(scope,task,p)).ToDictionary(g=>g.Key,g=>g.ToArray());
        if(groups.ContainsKey("included") || groups.ContainsKey("excluded"))
        {
            var lines=groups.Select(pair=>{
                var title=pair.Key switch {"included"=>Lang.Text("이미 포함","Already included"),"excluded"=>Lang.Text("제외 경로","Excluded paths"),"rejoin"=>Lang.Text("재편입 검토","Review rejoining"),_=>Lang.Text("신규 후보","New candidates")};
                return (Lang.English ? $"{title} ({pair.Value.Length}) · " : $"{title} {pair.Value.Length}개 · ")+string.Join(", ",pair.Value.Take(6))+
                    (pair.Value.Length>6?Lang.Text(" … (전체 목록은 --error-json)"," … (use --error-json for the full list)"):"");
            });
            throw new CliConflict(Lang.Text("범위를 변경하지 않았습니다.\n","Scope unchanged.\n")+string.Join("\n",lines),groups);
        }
        opts.Save="extension-"+Guid.NewGuid().ToString("N");
        var changes=Scan(head,head.Files,opts,settings);
        SavePoint(opts.Save,head,changes,opts);
        var extra=Read<ReviewPoint>(ReviewPath(opts.Save));
        var revisions=task.Extensions??new();
        foreach(var path in added)
        {
            revisions[path]=head.Revision;
            if(!task.Released(path)) continue;
            task.Handoffs?.Remove(path);
            task.EditHistory?.Remove(path);
            task.PartialReviews?.Remove(path);
            task.AtomicPolicies?.Remove(path);
            task.AtomicEdits?.Remove(path);
            if(task.BriefReviews is {} reviews)
                foreach(var key in reviews.Keys.Where(k=>k==path || k.EndsWith("|"+path,StringComparison.Ordinal)).ToArray())
                    reviews.Remove(key);
            task.Owners.Remove(path);
            point.Files.Remove(path);
            point.Deleted.Remove(path);
        }
        foreach(var f in changes) task.Owners.Add(f.Path,settings.Assigned.GetValueOrDefault(f.Path,""));
        foreach(var pair in extra.Deleted) point.Deleted[pair.Key]=pair.Value;
        foreach(var pair in extra.Files) point.Files.Add(pair.Key,pair.Value);
        var merged=point with {Name="task-"+Guid.NewGuid().ToString("N"),
            Scope=point.Scope! with {Paths=[..point.Scope.Paths,..added.Where(p=>!scope.Contains(p))]},
            Fingerprint=HashText(point.Fingerprint+extra.Fingerprint)};
        Write(ReviewPath(merged.Name),merged);
        // Preserve comparisons for unaffected paths, including paths absent at checkpoint time.
        var unreviewed=task.Reviewed==null?null:new HashSet<string>(task.Unreviewed??[]);
        unreviewed?.UnionWith(added);
        var policies=new Dictionary<string,string>(task.AtomicPolicies??[]);
        CheckoutPolicy.ApplyDefaults(task,settings,extra.Files.Keys,policies);
        settings.Tasks[name]=task with {Updated=DateTimeOffset.UtcNow,Baseline=merged.Name,Extensions=revisions,
            AtomicPolicies=policies,Unreviewed=unreviewed};
        pendingStore.Save(settings);
        return new {name,baseline=merged.Name,previous=point.Name,extension=extra.Name,added,head=head.Revision};
    }

    object ReviewTask(Snapshot head,ReviewPoint point,Options opts,Settings settings)
    {
        if(opts.Limit!=null) throw new ArgumentException(Lang.Text("task review는 범위를 파일로 제한하세요.","Limit task review to individual files."));
        opts.Stat=opts.Json=true;
        opts.TotalsOnly=opts.Summary;
        var current=Scan(head,head.Files,opts,settings);
        var delta=Scan(head,point.Files,opts,settings,deleted:point.Deleted);
        var start=RenderDiff(delta,point.Files,opts,new {total=delta.Length},head.Revision,point.Revision);
        opts.Since=null;
        var final=RenderDiff(current,head.Files,opts,new {total=current.Length},head.Revision,null);
        opts.Since=point.Name;
        if(!current.SequenceEqual(Scan(head,head.Files,opts,settings))) throw new CliConflict(Lang.Text("검토 중 파일 변경","File changed during review"));
        return new {head=head.Revision,baseline=point.Name,againstStart=start,againstHead=final};
    }
}

