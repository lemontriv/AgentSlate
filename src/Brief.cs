using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed partial class Store
{
    // Render from the captured snapshot, then revalidate under the gate.
    static class ReviewService
    {
        // Coordinates are zero-based boundaries. Empty sides of unified ranges already use boundaries.
        readonly record struct Span(int Start,int Removed,int At,int Added);
        static readonly Regex RangePattern=new(@"-(\d+),(\d+) \+(\d+),(\d+)");
        static Span Parse(Match m)
        {
            int removed=int.Parse(m.Groups[2].Value),added=int.Parse(m.Groups[4].Value);
            return new(int.Parse(m.Groups[1].Value)-(removed>0?1:0),removed,
                int.Parse(m.Groups[3].Value)-(added>0?1:0),added);
        }

        internal static void Sources(StringBuilder output,string patch,AtomicNotice[] history,string? head,string? current,bool expand)
        {
            var steps=new List<(Span[] Edits,string? Task)>();
            foreach(var entry in history.Reverse())
            {
                if(current==head) break;
                if(entry.After!=current || entry.Ranges is not {} ranges) break;
                var matches=RangePattern.Matches(ranges);
                if(matches.Count==0 || string.Join(" ",matches.Select(m=>m.Value))!=ranges) break;
                steps.Add((matches.Select(Parse).ToArray(),entry.AuthorTask));
                current=entry.Before;
            }
            // Walk back through each snapshot. Only a whole, isolated replacement has a unique source.
            string? SourceOf(Span change)
            {
                if(current!=head) return null;
                int at=change.At,length=change.Added;
                bool found=false;
                string? source=null;
                foreach(var (edits,task) in steps)
                {
                    int shift=0;
                    foreach(var e in edits)
                    {
                        if(e.At+e.Added<at) { shift+=e.Removed-e.Added; continue; }
                        if(e.At>at+length) break;
                        if(found || e.At!=at || e.Added!=length || e.Removed!=change.Removed) return null;
                        found=true;
                        source=task;
                        length=e.Removed;
                        break;
                    }
                    at+=shift;
                }
                return found && at==change.Start?source:null;
            }
            var names=new SortedSet<string>(StringComparer.Ordinal);
            int unknown=0,count=0;
            foreach(Match hunk in Regex.Matches(patch,@"(?m)^@@ (-\d+,\d+ \+\d+,\d+) @@"))
            {
                string range=hunk.Groups[1].Value;
                var name=SourceOf(Parse(RangePattern.Match(range)));
                if(name==null) unknown++; else names.Add(name);
                if(++count<=32 || expand) output.AppendLine($"  {range} task={(name==null?"unknown":JsonSerializer.Serialize(name,Json))}");
            }
            output.AppendLine($"  tasks={JsonSerializer.Serialize(names,Json)} unknown={unknown} ranges={count} omitted={(expand?0:Math.Max(0,count-32))}");
        }
        internal static string Key(string reviewer,string path)=>HashText(reviewer)+"|"+path;
        internal static string Actor(WorkTask task,AtomicNotice item)=>
            item.Actor==null || task.CheckoutThread==null?"unknown":item.Actor==task.CheckoutThread?"owner":"peer";
    }
    object Brief(string name,WorkTask task,Settings state,Snapshot head,ReviewPoint start,Options scope,
        Selection[] selected,Dictionary<string,string> warnings,int unassignedOnly,int foreign,string? ack,bool full,string version,bool partialReview)
    {
        var reviewer=CheckoutThread;
        var pending=selected.ToDictionary(f=>f.Path);
        var known=new Dictionary<string,string>(task.BriefReviews??[]);
        var stamps=new Dictionary<string,string>();
        var output=new StringBuilder();
        int same=0,changed=0;
        int reused=0,separate=0,binary=0;
        bool complete=warnings.Count==0;
        bool expand=full || ack!=null;
        foreach(var path in scope.Paths.Distinct().Order(StringComparer.Ordinal))
        {
            var initial=start.Files.GetValueOrDefault(path);
            var committed=head.Files.GetValueOrDefault(path);
            var file=pending.GetValueOrDefault(path)??new Selection(path,committed?.Hash,committed?.Size??0);
            if(initial==null && committed==null && file.Hash==null)
                throw new CliConflict(Lang.Text("검토 대상 누락: ","Missing review target: ")+path);
            string? owner=state.Assigned.GetValueOrDefault(path);
            var notice=task.AtomicEdits?.GetValueOrDefault(path);
            var history=task.EditHistory?.GetValueOrDefault(path)??(notice==null?[]:[notice]);
            var stamp=HashText(JsonSerializer.Serialize(new {version=3,name,task.Started,path,revision=committed?.Revision,reviewer,history,
                initial=initial?.Hash,committed=committed?.Hash,file.Hash,file.IndexId,owner,policy=task.Policy(path),notice},Json));
            stamp+=":"+(notice?.Count??0);
            stamps.Add(path,stamp);
            var previous=reviewer==null?null:known.GetValueOrDefault(ReviewService.Key(reviewer,path));
            var warning=warnings.GetValueOrDefault(path);
            if(previous==stamp) same++;
            else if(previous!=null) changed++;
            if(previous==stamp && warning==null && !full) { reused++; continue; }

            bool fromStart=initial?.Hash!=file.Hash,fromHead=committed?.Hash!=file.Hash;
            output.Append(path).Append(" [").Append(owner??"-").Append(']');
            if(previous!=null && previous!=stamp) output.Append(" changed-since-brief");
            if(warning!=null) output.Append(" ! ").Append(warning);
            int seen=0;
            if(!full && previous!=null) int.TryParse(previous.Split(':').Last(),out seen);
            if(notice!=null && notice.Count>seen)
            {
                var actor=ReviewService.Actor(task,notice);
                if(notice.Count>1)
                {
                    output.Append($" optimistic={notice.Count}");
                    if(history.Length<notice.Count-seen) output.Append(" history-truncated");
                    foreach(var item in history.SkipLast(1).Where(h=>h.Count>seen))
                        output.Append($" {ReviewService.Actor(task,item)}/{item.Via} {item.Ranges}");
                }
                output.Append($" last={actor}/{notice.Via} {notice.Ranges}");
                if(notice.After!=file.Hash) output.Append(" later-edits");
            }
            if(!fromStart && !fromHead) { output.AppendLine(" unchanged"); continue; }

            output.AppendLine();
            bool fileComplete=true,isBinary=false;
            Dictionary<string,int>? styles=full && !partialReview?null:new();
            if(initial?.Hash==committed?.Hash)
                fileComplete&=BriefDiff(output,"start=head",file,committed,expand,styles,ref isBinary,history);
            else
            {
                if(fromStart) fileComplete&=BriefDiff(output,"start",file,initial,expand,styles,ref isBinary);
                else output.AppendLine("start unchanged");
                if(fromHead) fileComplete&=BriefDiff(output,"head",file,committed,expand,styles,ref isBinary,history);
                else output.AppendLine("head unchanged");
            }
            if(!fileComplete) separate++;
            if(isBinary) binary++;
            complete&=fileComplete;
        }
        using var gate=Gate(ack==null);
        if(head.Revision!=Head() || version!=pendingStore.Version()) throw new CliConflict(Lang.Text("검토 중 작업 변경","Task changed during review"));
        if(!selected.SequenceEqual(Scan(head,head.Files,scope,state))) throw new CliConflict(Lang.Text("검토 중 파일 변경","File changed during review"));
        // A partial checkpoint proof cannot be reused for a normal brief.
        var digest=partialReview
            ? HashText(JsonSerializer.Serialize(new {mode="partial",head.Revision,task.Reviewed,task.Baseline,
                prior=stamps.Keys.Select(p=>task.PartialReviews?.GetValueOrDefault(p)),stamps},Json))
            : HashText(JsonSerializer.Serialize(stamps,Json));
        var proof=Convert.ToBase64String(Convert.FromHexString(digest)).TrimEnd('=').Replace('+','-').Replace('/','_');
        if(ack!=null)
        {
            if(reviewer==null || !complete || proof!=ack) throw new CliConflict(Lang.Text("검토 지문 또는 작업 상태가 달라졌습니다. 다시 검토하세요.","Review fingerprint or task state changed. Review again."));
            foreach(var (path,stamp) in stamps) known[ReviewService.Key(reviewer,path)]=stamp;
            if(partialReview)
            {
                if(stamps.Count!=pending.Count || stamps.Keys.Any(p=>!pending.ContainsKey(p) || state.Assigned.GetValueOrDefault(p)!=name))
                    throw new CliConflict(Lang.Text("담당 변경 파일만 부분 검토할 수 있습니다.","Partial review requires changed files assigned to this task."));
                var id="partial-"+Guid.NewGuid().ToString("N");
                SavePoint(id,head,selected,scope);
                var points=new Dictionary<string,string>(task.PartialReviews??[]);
                foreach(var path in stamps.Keys) points[path]=id;
                state.Tasks[name]=task with {BriefReviews=known,PartialReviews=points,Updated=DateTimeOffset.UtcNow};
                pendingStore.Save(state);
                return new {acknowledged=stamps.Count,partialCheckpoint=true};
            }
            state.Tasks[name]=task with {BriefReviews=known};
            pendingStore.Save(state);
            return new {acknowledged=stamps.Count};
        }
        var header=$"HEAD {head.Revision}";
        if(partialReview) header+=" partial-review";
        if(stamps.Count>1) header+=$" files={stamps.Count}";
        if(same+changed>0) header+=$" same={same} changed={changed} new={stamps.Count-same-changed}";
        if(reused>0) header+=$" reused={reused}";
        if(warnings.Count>0) header+=$" conflicts={warnings.Count}";
        output.Insert(0,header+"\n");
        if(!complete) output.AppendLine($"INCOMPLETE: conflicts={warnings.Count} unassignedOnly={unassignedOnly} foreign={foreign} separate={separate} binary={binary}");
        else if(reviewer!=null && reused!=stamps.Count) output.AppendLine("ack "+proof);
        var result=new ConsoleText(output.ToString());
        return complete?result:new StrictConflict(result);
    }

    static bool AppendBriefLines(StringBuilder output,string body)
    {
        const int limit=512;
        var rows=body.Split('\n');
        if(rows.All(row=>row.Length<=limit+1)) { output.Append(body); return true; }

        // Pair replacements by ordinal inside each zero-context hunk.
        var pairs=new Dictionary<int,int>();
        var deleted=new Queue<int>();
        for(int i=0;i<rows.Length;i++)
        {
            if(rows[i].StartsWith('@')) deleted.Clear();
            else if(rows[i].StartsWith('-')) deleted.Enqueue(i);
            else if(rows[i].StartsWith('+') && deleted.TryDequeue(out int old))
            {
                pairs[i]=old;
                pairs[old]=i;
            }
        }
        for(int i=0;i<rows.Length-1;i++)
        {
            var row=rows[i];
            if(row.Length<=limit+1) { output.Append(row).Append('\n'); continue; }
            int start=0,end=row.Length-1;
            if(pairs.TryGetValue(i,out int neighbor))
            {
                var other=rows[neighbor].AsSpan(1);
                var value=row.AsSpan(1);
                start=value.CommonPrefixLength(other);
                int suffix=0;
                while(end>start && other.Length-suffix>start && value[end-1]==other[^(suffix+1)])
                { end--; suffix++; }
            }
            output.AppendLine($"{row[0]} length={row.Length-1} changed=[{start},{end})");
        }
        output.AppendLine(Lang.Text("긴 줄 생략: --full","Long line omitted. Use --full"));
        return false;
    }

    bool BriefDiff(StringBuilder output,string label,Selection file,Blob? basis,bool expand,Dictionary<string,int>? styles,ref bool isBinary,AtomicNotice[]? history=null)
    {
        var opts=new Options("diff",[]){Structured=file.Path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)};
        var diff=Describe(file,basis,opts,null,0);
        isBinary|=diff.Kind=="binary";
        output.Append(label);
        if(diff.Item!="modified" || diff.Kind!="text") output.Append(' ').Append(diff.Item).Append(' ').Append(diff.Kind);
        output.AppendLine();
        if(diff.Notice!=null) { output.AppendLine(diff.Notice); return false; }
        if(diff.Patch!=null)
        {
            // Skip the two filename lines. Keep hunk offsets and end-of-file markers.
            int header=diff.Patch.IndexOf('\n',diff.Patch.IndexOf('\n')+1);
            var body=diff.Patch[(header+1)..];
            if(history!=null && (history.Length>0 || expand))
                ReviewService.Sources(output,body,history,basis?.Hash,file.Hash,expand);
            if(expand) output.Append(body);
            else if(!AppendBriefLines(output,body)) return false;
        }
        if(diff.Properties!=null)
            foreach(var p in diff.Properties)
                output.AppendLine($"{(p.Kind=="moved"?"moved ":"")}{JsonSerializer.Serialize(p.Path,Json)} {p.Before??"(missing)"} -> {p.After??"(missing)"}");
        if(diff.Cells!=null)
            foreach(var cell in diff.Cells) output.AppendLine(cell.Display(styles));
        if(diff.Properties?.Count==0 || diff.Cells?.Count==0)
        {
            output.AppendLine(Lang.Text("구조 외 변경: 원본 확인 필요","Change outside the structure. Check the source."));
            return false;
        }
        return true;
    }
}

