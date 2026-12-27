static class CheckoutPolicy
{
    internal static string Extension(string path)=>Path.GetExtension(path).ToLowerInvariant();
    internal static bool SharedText(string path)=>Extension(path) is ".md" or ".txt" or ".json" or ".cpp" or ".cs" or ".ini";
    internal static bool ExplicitText(string path)=>SharedText(path) || Extension(path) is ".h" or ".hpp";
    internal static bool ExclusiveFile(string path)=>Extension(path) is ".xlsx" or ".uasset" or ".umap";

    internal static void RequireShareable(string path)
    {
        if(!ExplicitText(path)) throw new ArgumentException(Lang.Text("사전 공유를 지원하지 않는 형식: ","Format does not support advance sharing: ")+path);
    }

    // Preserve the policy identifier in saved tasks and CLI responses.
    internal static string Normalize(string mode)=>mode=="allow-optimistic"?"allow-atomic":mode;
    internal static bool Supported(string mode)=>mode is "allow-atomic" or "key-required" or "exclusive";

    internal static void ApplyDefaults(WorkTask task,Settings state,IEnumerable<string> paths,Dictionary<string,string> policies)
    {
        if(state.AtomicDefaults.Count==0) return;
        var rules=state.AtomicDefaults.OrderByDescending(pair=>pair.Key.Length).ToArray();
        foreach(var path in paths)
        {
            if(!ExplicitText(path) || policies.ContainsKey(path) || task.Released(path)) continue;
            foreach(var (folder,mode) in rules)
            {
                if(!path.StartsWith(folder+"/",StringComparison.Ordinal)) continue;
                // Keep existing Markdown grants narrow. More specific folder rules take precedence.
                if(mode=="allow-text")
                {
                    if(SharedText(path)) policies[path]="allow-atomic";
                }
                else if(mode!="allow-atomic" || Extension(path)==".md") policies[path]=mode;
                break;
            }
        }
    }
}

sealed partial class Store
{
    public object AtomicDefault(string folder,string mode)
    {
        folder=Relative(folder,true);
        if(mode is not ("clear" or "allow-text") && !CheckoutPolicy.Supported(mode)) throw new ArgumentException(Lang.Text("잘못된 기본 정책","Invalid default policy"));
        using var gate=Gate();
        var state=Load();
        if(mode=="clear") state.AtomicDefaults.Remove(folder);
        else
        {
            if(Lookup(folder,true,true) is not DirectoryInfo) throw new DirectoryNotFoundException(folder);
            state.AtomicDefaults[folder]=mode;
        }
        pendingStore.Save(state);
        return new {folder,mode};
    }

    Dictionary<string,Options> ActiveScopes(Settings state)
    {
        var result=new Dictionary<string,Options>();
        foreach(var (name,task) in state.Tasks)
        {
            var scope=new Options("status",[]);
            scope.Restrict(Read<ReviewPoint>(ReviewPath(task.Baseline)).Scope??throw new IOException(Lang.Text("작업 범위 누락","Missing task scope")));
            result.Add(name,scope);
        }
        return result;
    }
}

