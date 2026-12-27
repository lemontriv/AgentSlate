sealed partial class Store
{
    record Usage(DateTimeOffset Time,string Command,string? Error,long Ms,int Bytes,bool Truncated,bool Reused,bool Retry);
    string UsageFile=>Path.Combine(Data,"usage",Path.GetFileName(Repo)+".json");
    public static string CommandLabel(string[] args)
    {
        // Only constants from this allowlist can enter local telemetry.
        if(args is ["review","brief",..]) return "review brief";
        if(args is ["task","find",..] && args.Skip(2).TakeWhile(a=>a!="--").Contains("--by-file"))
            return "task find --by-file";
        if(args is ["task","resolve",_,..]) return args switch {
            [_,_,_]=>"task resolve",
            [_,_,_,"handoff"]=>"task resolve handoff preview",
            [_,_,_,"handoff","--fingerprint",_,..]=>"task resolve handoff apply",
            [_,_,_,"allow","--fingerprint",_]=>"task resolve allow",
            _=>"task resolve other"
        };
        if(args is ["optimistic","prepare" or "apply" or "default" or "check" or "allow" or "revoke" or "policy",..]
            or ["edit","prepare" or "apply",..] or ["atomic","default" or "check" or "apply" or "allow" or "revoke" or "policy",..]
            or ["task", "begin" or "start" or "resume" or "check" or "checkpoint" or "list" or "find" or "adopt" or "extend" or "close" or "finish" or "review" or "handoff" or "board" or "progress" or "request" or "inbox" or "reply" or "cancel",..]
            or ["task","build",..]
            or ["cl","claim" or "check" or "create" or "rename" or "move" or "delete" or "show" or "list",..]) return args[0]+" "+args[1];
        return args.FirstOrDefault() switch {
            "status" or "review" or "diff" or "check" or "task" or "cl" or "conflicts" or "log" or "history" or
            "explain" or "stats"=>args[0],
            _=>"other"
        };
    }

    Usage[] UsageHistory()=>File.Exists(UsageFile)?Read<Usage[]>(UsageFile):[];
    public void RecordUsage(string command,string? error,long ms,int bytes,bool truncated,bool reused)
    {
        try
        {
            using var mutex=new Mutex(false,"SlateUsage-"+Path.GetFileName(Repo));
            try { if(!mutex.WaitOne(250)) return; }
            catch(AbandonedMutexException) {}
            try
            {
                var now=DateTimeOffset.UtcNow;
                var history=UsageHistory().Where(e=>e.Time>=now.AddDays(-30)).TakeLast(4095).ToList();
                var last=history.LastOrDefault();
                bool retry=last?.Error!=null && last.Command==command && now-last.Time<TimeSpan.FromMinutes(5);
                history.Add(new(now,command,error,ms,bytes,truncated,reused,retry));
                Write(UsageFile,history,true);
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch(Exception) { /* Usage collection must never change the outcome of a repository operation. */ }
    }

    public object UsageStats(string[] args)
    {
        int days=7;
        bool failures=false,slow=false;
        for(int i=0;i<args.Length;i++)
        {
            if(args[i]=="--failures") failures=true;
            else if(args[i]=="--slow") slow=true;
            else if(args[i]=="--since" && ++i<args.Length && args[i].EndsWith('d') &&
                int.TryParse(args[i][..^1],out int n) && n is >=1 and <=30) days=n;
            else throw new ArgumentException("stats --since 1d..30d [--failures] [--slow]");
        }
        var since=DateTimeOffset.UtcNow.AddDays(-days);
        var all=UsageHistory().Where(e=>e.Time>=since).ToArray();
        var selected=all.Where(e=>(!failures || e.Error!=null) && (!slow || e.Ms>=1000)).ToArray();
        var starts=all.Where(e=>e.Command is "task begin" or "task start" && e.Error==null).ToArray();
        int checks=all.Count(e=>e.Command is "task check" or "task finish" && e.Error is null or "conflict");
        int reused=starts.Count(e=>e.Reused);
        double? Ratio(int count)=>starts.Length==0?null:Math.Round((double)count/starts.Length,3);
        return new {since,recorded=all.Length,matched=selected.Length,slowMs=1000,
            workflow=new {starts=starts.Length,checks,reused,checksPerStart=Ratio(checks),reuseRate=Ratio(reused)},
            commands=selected.GroupBy(e=>e.Command).OrderByDescending(g=>g.Count()).Select(g=>new {
                command=g.Key,calls=g.Count(),averageMs=Math.Round(g.Average(e=>e.Ms),1),maxMs=g.Max(e=>e.Ms),
                outputBytes=g.Sum(e=>(long)e.Bytes),maxBytes=g.Max(e=>e.Bytes),truncated=g.Count(e=>e.Truncated),
                possibleRetries=g.Count(e=>e.Retry),failures=g.Where(e=>e.Error!=null).GroupBy(e=>e.Error!).ToDictionary(k=>k.Key,k=>k.Count())
            })};
    }
}

