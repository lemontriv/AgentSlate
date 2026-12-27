using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.Encodings.Web;

static class WorkbookDiff
{
    public record Cell(string Type,string? Value,string? Formula,string? Style);
    public record Change(string Sheet,string? Key,string? BeforeAddress,string? AfterAddress,Cell? Before,Cell? After,string Kind,string? RowChange=null)
    {
        static readonly JsonSerializerOptions DisplayJson=new(Store.Json){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        static string Format(Cell? cell,Dictionary<string,int>? styles)
        {
            if(styles==null || cell==null) return JsonSerializer.Serialize(cell,DisplayJson);
            string text=JsonSerializer.Serialize(cell.Type,DisplayJson)+":"+JsonSerializer.Serialize(cell.Value,DisplayJson);
            if(cell.Formula!=null) text+=" formula="+JsonSerializer.Serialize(cell.Formula,DisplayJson);
            if(cell.Style!=null)
            {
                styles.TryAdd(cell.Style,styles.Count+1);
                text+=" style=S"+styles[cell.Style];
            }
            return text;
        }
        public string Display(Dictionary<string,int>? styles=null)=>$"  {JsonSerializer.Serialize(Sheet,DisplayJson)} {BeforeAddress??"-"} -> {AfterAddress??"-"} "+
            (Key==null?"":$"[{JsonSerializer.Serialize(Key,DisplayJson)}] ")+(RowChange==null?"":RowChange+" ")+Kind+" "+
            Format(Before,styles)+" -> "+Format(After,styles);
    }
    public static IEnumerable<string> StyleSummary(List<Change> cells)
    {
        var styles=new Dictionary<string,int>();
        string Label(string style)
        {
            styles.TryAdd(style,styles.Count+1);
            return "S"+styles[style];
        }
        var groups=new Dictionary<(string Sheet,string From,string To,string Column),List<int>>();
        foreach(var cell in cells)
        {
            var address=cell.AfterAddress;
            if(cell.Kind=="style" && address!=null && address==cell.BeforeAddress &&
               cell.Before?.Style is string from && cell.After?.Style is string to)
            {
                int n=address.TakeWhile(char.IsAsciiLetter).Count();
                if(n>0 && int.TryParse(address.AsSpan(n),out int row) && row>0 && address[n..]==row.ToString())
                {
                    var key=(cell.Sheet,from,to,address[..n]);
                    if(!groups.TryGetValue(key,out var rows)) groups[key]=rows=[];
                    rows.Add(row);
                    continue;
                }
            }
            yield return cell.Display(styles);
        }
        foreach(var (key,rows) in groups)
        {
            rows.Sort();
            for(int i=0;i<rows.Count;i++)
            {
                int first=rows[i];
                while(i+1<rows.Count && rows[i+1]==rows[i]+1) i++;
                string range=key.Column+first+(first==rows[i]?"":":"+key.Column+rows[i]);
                yield return $"  {JsonSerializer.Serialize(key.Sheet,Store.Json)} {range} style {Label(key.From)} -> {Label(key.To)} count={rows[i]-first+1}";
            }
        }
    }

    record Entry(string Address,Cell Data);
    record Index(string? Key,string Column);
    static string RichText(XElement node,XNamespace ns)=>string.Concat(node.Elements().Select(e=>
        e.Name==ns+"t"?e.Value:e.Name==ns+"r"?e.Element(ns+"t")?.Value:""));

    static string[] StyleKeys(XElement root)
    {
        var ns=root.Name.Namespace;
        XElement[] Items(string name)=>root.Element(ns+name)?.Elements().ToArray()??[];
        var fonts=Items("fonts");
        var fills=Items("fills");
        var borders=Items("borders");
        var formats=Items("numFmts").ToDictionary(x=>(string)x.Attribute("numFmtId")!);
        string Key(XElement xf)
        {
            XElement? Item(string attr,XElement[] items)=>items.ElementAtOrDefault((int?)xf.Attribute(attr)??0);
            string data=string.Join("\n",xf,Item("fontId",fonts),Item("fillId",fills),Item("borderId",borders),
                formats.GetValueOrDefault((string?)xf.Attribute("numFmtId")??"0"));
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)));
        }
        return Items("cellXfs").Select(Key).ToArray();
    }

    static Dictionary<string,Dictionary<Index,Entry>> Read(Stream? stream,string? key,bool ignoreStyle)
    {
        Dictionary<string,Dictionary<Index,Entry>> result=new();
        if(stream==null) return result;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read,true);
        long budget=64*1024*1024;
        XElement Load(string path)
        {
            var part=zip.GetEntry(path)??throw new InvalidDataException(Lang.Text("Excel 구성 요소 누락: ","Missing Excel component: ")+path);
            if((budget-=part.Length)<0) throw new InvalidDataException(Lang.Text("Excel XML 64 MiB 초과","Excel XML exceeds 64 MiB"));
            using var input=part.Open();
            using var reader=XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
                XmlResolver=null,MaxCharactersInDocument=part.Length+1 });
            return XElement.Load(reader);
        }
        var book=Load("xl/workbook.xml");
        var ns=book.Name.Namespace;
        var rels=Load("xl/_rels/workbook.xml.rels").Elements()
            .Where(r=>r.Attribute("TargetMode")?.Value!="External")
            .ToDictionary(r=>(string)r.Attribute("Id")!,r=>(string)r.Attribute("Target")!);
        string[] strings=zip.GetEntry("xl/sharedStrings.xml")==null?[]:
            Load("xl/sharedStrings.xml").Elements(ns+"si").Select(n=>RichText(n,ns)).ToArray();
        var styles=ignoreStyle || zip.GetEntry("xl/styles.xml")==null ? [] : StyleKeys(Load("xl/styles.xml"));
        int count=0;
        foreach(var sheet in book.Element(ns+"sheets")?.Elements(ns+"sheet")??[])
        {
            string name=(string?)sheet.Attribute("name")??throw new InvalidDataException(Lang.Text("시트 이름 누락","Missing sheet name"));
            string id=sheet.Attributes().FirstOrDefault(a=>a.Name.LocalName=="id")?.Value??"";
            if(!rels.TryGetValue(id,out string? path)) throw new InvalidDataException(Lang.Text("시트 연결 누락","Missing sheet relationship"));
            var root=Load(path.StartsWith('/')?path[1..]:"xl/"+path);
            var entries=result[name]=new Dictionary<Index,Entry>();
            string? keyColumn=null;
            HashSet<string> keys=[];
            foreach(var row in root.Element(ns+"sheetData")?.Elements(ns+"row")??[])
            {
                Dictionary<string,Entry> values=new();
                foreach(var cell in row.Elements(ns+"c"))
                {
                    if(++count>250000) throw new InvalidDataException(Lang.Text("Excel 250000셀 초과","Excel exceeds 250000 cells"));
                    string address=(string?)cell.Attribute("r")??throw new InvalidDataException(Lang.Text("셀 주소 누락","Missing cell address"));
                    string col=new(address.TakeWhile(char.IsAsciiLetter).ToArray());
                    string type=(string?)cell.Attribute("t")??"n";
                    string? value=cell.Element(ns+"v")?.Value;
                    var formula=cell.Element(ns+"f");
                    string? expression=formula?.Value;
                    if(formula?.Attribute("t")?.Value=="shared")
                        expression=$"shared[{(string?)formula.Attribute("si")}] "+expression;
                    if(type=="s")
                    {
                        if(!int.TryParse(value,out int i) || (uint)i>=strings.Length) throw new InvalidDataException(Lang.Text("잘못된 문자열 인덱스","Invalid string index"));
                        value=strings[i]; type="str";
                    }
                    if(type=="inlineStr") { value=cell.Element(ns+"is") is XElement inline?RichText(inline,ns):""; type="str"; }
                    string? style=null;
                    if(!ignoreStyle && int.TryParse((string?)cell.Attribute("s")??"0",out int styleId))
                        style=(uint)styleId<styles.Length?styles[styleId]:styleId.ToString();
                    if(value==null && expression==null && (ignoreStyle || cell.Attribute("s")==null)) continue;
                    values.Add(col,new(address,new(type,value,expression,style)));
                }
                if(values.Count==0) continue;
                string? rowKey=null;
                if(key!=null)
                {
                    if(keyColumn==null)
                    {
                        var matching=values.Where(p=>key.Equals(p.Value.Data.Value,StringComparison.OrdinalIgnoreCase)).ToArray();
                        if(matching.Length!=1) throw new IOException((Lang.English ? $"{name}: first row requires a unique {key} column." : $"{name}: 첫 행에 고유한 {key} 열이 필요합니다."));
                        keyColumn=matching[0].Key;
                    }
                    else
                    {
                        rowKey=values.GetValueOrDefault(keyColumn)?.Data.Value;
                        if(string.IsNullOrEmpty(rowKey) || !keys.Add(rowKey)) throw new IOException((Lang.English ? $"{name}: empty or duplicate {key} key." : $"{name}: 비어 있거나 중복된 {key} 키입니다."));
                    }
                }
                foreach(var (column,v) in values)
                    entries.Add(new(rowKey,key==null?v.Address:column),v);
            }
        }
        return result;
    }

    public static List<Change> Compare(Stream? old,Stream? current,string? key,bool ignoreStyle)
    {
        var a=Read(old,key,ignoreStyle);
        var b=Read(current,key,ignoreStyle);
        List<Change> changes=[];
        foreach(var name in a.Keys.Union(b.Keys))
        {
            var left=a.GetValueOrDefault(name)??new();
            var right=b.GetValueOrDefault(name)??new();
            if(!a.ContainsKey(name) || !b.ContainsKey(name))
                changes.Add(new(name,null,null,null,null,null,a.ContainsKey(name)?"sheet-deleted":"sheet-added"));
            string? Row(Index i)=>key!=null?i.Key:new string(i.Column.Where(char.IsAsciiDigit).ToArray());
            var leftRows=left.Keys.Select(Row).ToHashSet();
            var rightRows=right.Keys.Select(Row).ToHashSet();
            foreach(var index in left.Keys.Union(right.Keys))
            {
                var before=left.GetValueOrDefault(index);
                var after=right.GetValueOrDefault(index);
                if(before?.Data==after?.Data) continue;
                string kind=before==null?"added":after==null?"deleted":
                    before.Data.Formula!=after.Data.Formula?"formula":
                    before.Data.Value!=after.Data.Value || before.Data.Type!=after.Data.Type?"value":"style";
                var row=Row(index);
                string? rowChange=row==null?null:!leftRows.Contains(row)?"row-added":
                    !rightRows.Contains(row)?"row-deleted":null;
                changes.Add(new(name,index.Key,before?.Address,after?.Address,before?.Data,after?.Data,kind,rowChange));
            }
        }
        return changes;
    }
}
