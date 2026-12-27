using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

sealed partial class Store
{
    object CheckJson(WorkTask task,string[] args,Snapshot head)
    {
        int limit=20;
        if(args is [..var rest,"--limit",var count])
        {
            if(!int.TryParse(count,out limit) || limit is <1 or >200)
                throw new ArgumentException("--limit 1~200");
            args=rest;
        }
        if(args is ["--since",var review,"--files-from",var list])
            args=["--since",review,..ReadPaths(list)];
        if(args is not ["--since",var savedName,..var inputs] || inputs.Length==0 ||
           inputs.Any(p=>p.StartsWith('-') || !p.EndsWith(".json",StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("task json-check NAME --since REVIEW FILE.json... [--limit N]");
        var start=Read<ReviewPoint>(ReviewPath(task.Baseline));
        var saved=Read<ReviewPoint>(ReviewPath(savedName));
        var scope=new Options("status",inputs);
        scope.Restrict(start.Scope??throw new IOException(Lang.Text("작업 범위 누락","Missing task scope")));
        if(saved.Scope!=null) scope.Restrict(saved.Scope);
        var rules=new IgnoreRules(Root);
        var files=new List<object>();
        var details=new List<object>();
        var inspected=new List<Selection>();
        int total=0;
        foreach(var path in scope.Paths.Select(p=>Relative(p)).Distinct())
        {
            if(scope.Excludes(path) || task.Released(path) ||
               !rules.Includes(path,head.Files.ContainsKey(path)))
                throw new CliConflict(Lang.Text("검토 범위 밖입니다: ","Outside review scope: ")+path);
            RequireEditable(path);
            var entry=Lookup(path,false,true);
            if(entry!=null && (entry is not FileInfo || Lookup(path,true,true)==null))
                throw new IOException(Lang.Text("파일 경로를 확인하세요: ","Check file path: ")+path);
            var current=Inspect(path);
            inspected.Add(current);
            var initial=start.Files.GetValueOrDefault(path);
            var committed=head.Files.GetValueOrDefault(path);
            var reviewed=saved.Files.GetValueOrDefault(path);
            if(initial==null && committed==null && reviewed==null && current.Hash==null)
                throw new IOException(Lang.Text("검토 대상 누락: ","Missing review target: ")+path);
            var text=current.Hash==null?null:Text(Source(path));
            List<PropertyEdit> ChangesFrom(Blob? basis)
            {
                if(basis?.Hash==current.Hash) return [];
                if(basis is {Revision:null}) throw new CliConflict(Lang.Text("미커밋 검토 기준에는 원문이 없습니다. Git HEAD와 비교하세요: ","Dirty review has no stored text. Compare against Git HEAD: ")+path);
                try { return StructuredChanges(basis==null?null:ReadText(basis),text,false); }
                catch(JsonException e) { throw new IOException(Lang.Text("구조 분석 실패: ","Structured comparison failed: ")+path,e); }
            }
            int startCount=ChangesFrom(initial).Count;
            int headCount=initial?.Hash==committed?.Hash?startCount:ChangesFrom(committed).Count;
            var mismatches=ChangesFrom(reviewed);
            files.Add(new {path,startCount,headCount,mismatches=mismatches.Count});
            total+=mismatches.Count;
            foreach(var edit in mismatches.Take(limit-details.Count))
                details.Add(new {file=path,edit.Path,edit.Kind});
        }
        CheckHead(head.Revision,Head());
        if(inspected.Any(f=>Inspect(f.Path)!=f)) throw new CliConflict(Lang.Text("검토 중 파일 변경","File changed during review"));
        return new {head=head.Revision,since=savedName,files,mismatches=total,truncated=total>details.Count,details};
    }
    record PropertyEdit(string Path,string Kind,string? Before,string? After);

    static Dictionary<string,JsonElement>? ById(JsonElement array)
    {
        if(array.ValueKind!=JsonValueKind.Array) return null;
        var map=new Dictionary<string,JsonElement>();
        foreach(var item in array.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty("id",out var id) ||
                id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)) return null;
            var key=id.ValueKind==JsonValueKind.String?JsonSerializer.Serialize(id.GetString()):id.GetRawText();
            if(!map.TryAdd(key,item)) return null;
        }
        return map;
    }

    static Dictionary<string,string> FieldsOf(string text,JsonDocument? doc,JsonElement other,List<PropertyEdit>? moves)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        void Put(string path,string value)
        {
            if(!result.TryAdd(path,value)) throw new IOException(Lang.Text("중복 속성 경로: ","Duplicate property path: ")+path);
        }
        static string Escape(string name)=>name.Replace("~","~0").Replace("/","~1");
        void Visit(JsonElement value,string path,JsonElement peer)
        {
            if(value.ValueKind==JsonValueKind.Object)
            {
                Put(path,"{}");
                var peers=peer.ValueKind==JsonValueKind.Object
                    ? peer.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value):null;
                foreach(var child in value.EnumerateObject())
                    Visit(child.Value,path+"/"+Escape(child.Name),peers?.GetValueOrDefault(child.Name)??default);
            }
            else if(value.ValueKind==JsonValueKind.Array)
            {
                Put(path,"[]");
                int i=0;
                if(ById(value) is {} items && ById(peer) is {} others)
                {
                    if(moves!=null)
                    {
                        var keys=items.Keys.ToArray();
                        var fixedIds=Anchors(keys,others.Keys.ToArray()).Select(pair=>pair.Left).ToHashSet();
                        var positions=others.Keys.Select((key,index)=>(key,index)).ToDictionary(p=>p.key,p=>p.index);
                        for(int k=0;k<keys.Length;k++)
                            if(!fixedIds.Contains(k) && positions.TryGetValue(keys[k],out int target))
                                moves.Add(new(path+"/@id="+Escape(keys[k])+"/~index","moved",k.ToString(),target.ToString()));
                    }
                    foreach(var (key,item) in items)
                    {
                        var label=path+"/@id="+Escape(key);
                        if(!others.ContainsKey(key)) Put(label+"/~index",i.ToString());
                        Visit(item,label,others.GetValueOrDefault(key));
                        i++;
                    }
                }
                else foreach(var item in value.EnumerateArray())
                {
                    Visit(item,path+"/"+i,peer.ValueKind==JsonValueKind.Array && i<peer.GetArrayLength()?peer[i]:default);
                    i++;
                }
            }
            else Put(path,value.ValueKind==JsonValueKind.String?JsonSerializer.Serialize(value.GetString()):value.GetRawText());
        }
        void Element(XElement el,string path,int depth)
        {
            if(depth>100) throw new IOException(Lang.Text("XML 깊이 제한 초과","XML depth limit exceeded"));
            Put(path,string.Concat(el.Nodes().OfType<XText>().Select(x=>x.Value)));
            foreach(var attr in el.Attributes().Where(a=>!a.IsNamespaceDeclaration)) Put(path+"/@"+attr.Name,attr.Value);
            var counts=new Dictionary<XName,int>();
            foreach(var child in el.Elements())
            {
                int index=counts[child.Name]=counts.GetValueOrDefault(child.Name)+1;
                var key=child.Attributes().FirstOrDefault(a=>a.Name.LocalName is "id" or "Id" or "ID" or "name" or "Name");
                var label=key==null?index.ToString():"@"+key.Name+"="+JsonSerializer.Serialize(key.Value);
                Element(child,path+"/"+child.Name+"["+label+"]",depth+1);
            }
        }
        if(doc==null)
        {
            using var reader=XmlReader.Create(new StringReader(text),new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null });
            var root=XElement.Load(reader);
            Element(root,"/"+root.Name,0);
        }
        else
        {
            Visit(doc.RootElement,"$",other);
        }
        return result;
    }

    static List<PropertyEdit> StructuredChanges(string? a,string? b,bool xml)
    {
        using var first=xml || a==null?null:JsonDocument.Parse(a);
        using var second=xml || b==null?null:JsonDocument.Parse(b);
        List<PropertyEdit> changes=[];
        var left=a==null?new():FieldsOf(a,first,second?.RootElement??default,changes);
        var right=b==null?new():FieldsOf(b,second,first?.RootElement??default,null);
        changes.AddRange(left.Keys.Union(right.Keys).Where(p=>left.GetValueOrDefault(p)!=right.GetValueOrDefault(p))
            .Select(p=>new PropertyEdit(p,!left.ContainsKey(p)?"added":!right.ContainsKey(p)?"deleted":"modified",
                left.GetValueOrDefault(p),right.GetValueOrDefault(p))));
        return changes;
    }
}

