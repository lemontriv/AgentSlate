using System.Text;
using System.Text.Json;

sealed class CliConflict(string message,object? details=null):IOException(message)
{
    public object? Details {get;}=details;
}

sealed partial class Store
{
    static void CheckHead(string? expected,string head)
    {
        if(expected!=null && expected!=head) throw new CliConflict((Lang.English ? $"History changed: {expected} → {head}" : $"Git HEAD 변경: {expected} → {head}"));
    }

    static void CheckGroup(Settings settings,IEnumerable<string> paths,string expected)
    {
        foreach(string path in paths)
        {
            string actual=settings.Assigned.GetValueOrDefault(path,"");
            if(actual!=expected) throw new CliConflict((Lang.English ? $"CL mismatch: {path} (expected '{expected}', actual '{actual}')" : $"CL 불일치: {path} (예상 '{expected}', 현재 '{actual}')"));
        }
    }

    static string[] ReadPaths(string file)
    {
        var paths=File.ReadAllLines(Plain(file),new UTF8Encoding(false,true))
            .Where(p=>!string.IsNullOrWhiteSpace(p)).Select(p=>p.Replace('\\','/')).ToArray();
        if(paths.Length==0 || paths.Any(p=>p.EndsWith('/'))) throw new IOException(Lang.Text("파일 목록에 개별 파일 경로가 필요합니다.","File lists require individual file paths."));
        return paths;
    }

    static string[] ParseFields(string value,string allowed)
    {
        var names=value.Split(',',StringSplitOptions.TrimEntries).Distinct().ToArray();
        if(names.Except(allowed.Split(',')).Any()) throw new ArgumentException(Lang.Text("사용 가능한 필드: ","Available fields: ")+allowed);
        return names;
    }

    static object ProjectFields(IEnumerable<object> rows,string[]? fields)
    {
        if(fields==null) return rows;
        return rows.Select(row=>{
            var json=JsonSerializer.SerializeToElement(row,Json);
            return fields.ToDictionary(name=>name,name=>json.GetProperty(name));
        });
    }

    public object CliGroup(string action,string name,string[] args)
    {
        List<string> files=[];
        string? expectedHead=null;
        string? expectedCl=null;
        bool positional=false,create=false,contains=false;
        for(int i=0;i<args.Length;i++)
        {
            string Value()=>++i<args.Length ? args[i] : throw new ArgumentException(Lang.Text("옵션 값이 필요합니다.","Option value required."));
            if(positional || !args[i].StartsWith('-')) { files.Add(args[i]); continue; }
            switch(args[i])
            {
                case "--": positional=true; break;
                case "--create" when action=="claim": create=true; break;
                case "--contains" when action=="check": contains=true; break;
                case "--expected-head" when expectedHead==null: expectedHead=Value(); break;
                case "--expected-cl" when expectedCl==null: expectedCl=Value(); break;
                case "--files-from": files.AddRange(ReadPaths(Value())); break;
                default: throw new ArgumentException(Lang.Text("CL 옵션 오류: ","Invalid CL option: ")+args[i]);
            }
        }
        if(action is "claim" or "move")
            return ChangePending(action=="claim"?"claim":"group",new(Name:name,Paths:files.ToArray()),expectedHead,expectedCl,create);

        if(expectedCl!=null || action=="show" && files.Count>0) throw new ArgumentException("cl show NAME | cl check NAME FILE...");
        var state=Load();
        if(!state.Groups.Contains(name)) throw new IOException(Lang.Text("CL을 찾지 못했습니다.","CL not found."));
        var head=Head();
        CheckHead(expectedHead,head);
        if(contains)
        {
            if(files.Count==0) throw new ArgumentException("cl check NAME --contains FILE...");
            var paths=files.Select(p=>Relative(p)).Distinct(StringComparer.Ordinal).ToArray();
            CheckGroup(state,paths,name);
            return new {head,name,count=paths.Length,paths};
        }
        var members=state.Assigned.Where(p=>p.Value==name).Select(p=>p.Key).Order(StringComparer.Ordinal).ToArray();
        if(action=="check")
        {
            var expected=files.Select(p=>Relative(p)).ToHashSet(StringComparer.Ordinal);
            var missing=expected.Except(members).ToArray();
            var extra=members.Except(expected).ToArray();
            if(missing.Length+extra.Length>0)
                throw new CliConflict((Lang.English ? $"CL mismatch: missing {missing.Length} [{string.Join(", ",missing.Take(5))}], extra {extra.Length} [{string.Join(", ",extra.Take(5))}]" : $"CL 불일치: 누락 {missing.Length} [{string.Join(", ",missing.Take(5))}], 추가 {extra.Length} [{string.Join(", ",extra.Take(5))}]"));
        }
        return new {head,name,count=members.Length,paths=members};
    }

}

