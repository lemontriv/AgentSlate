record ClImage(string[] Groups,Dictionary<string,string> Assigned,Dictionary<string,WorkTask> Tasks)
{
    public static ClImage From(Settings s)=>new(s.Groups.ToArray(),new(s.Assigned),new(s.Tasks));
    public bool Matches(Settings s)=>Groups.SequenceEqual(s.Groups) && Assigned.Count==s.Assigned.Count &&
        Assigned.All(p=>s.Assigned.GetValueOrDefault(p.Key)==p.Value) && Tasks.Count==s.Tasks.Count &&
        Tasks.All(p=>s.Tasks.GetValueOrDefault(p.Key)?.Baseline==p.Value.Baseline);
}
record Activity(DateTimeOffset Time,string Action,string Revision,string[] Paths,
    ClImage? Before=null,ClImage? After=null,string? Detail=null);

sealed partial class Store
{
    // Keep Assignment changes and their audit records in the same atomic pending.json write.
    static void RecordEvent(Settings state,string action,string revision,string[] paths,
        ClImage? before=null,string? detail=null)
    {
        foreach(var path in paths) state.AtomicKeys.Remove(path);
        state.Events.Insert(0,new(DateTimeOffset.UtcNow,action,revision,paths,before,
            before==null?null:ClImage.From(state),detail));
        if(state.Events.Count>200) state.Events.RemoveRange(200,state.Events.Count-200);
    }
}

