global using static TextDiff;
using System.Text;
using System.Xml;

sealed partial class Store
{
    record FileDiff(string Path,string Item,string Kind,int? Insertions=null,int? Deletions=null,
        string? Patch=null,List<WorkbookDiff.Change>? Cells=null,string? Notice=null,
        List<PropertyEdit>? Properties=null,RowSummary? Rows=null);
    record RowSummary(int Added,int Deleted,int Modified);

    static string Text(string path)
    {
        using var file=File.OpenRead(path);
        return ReadStream(file);
    }

    static string ReadStream(Stream stream)
    {
        if(stream.Length>1024*1024) throw new InvalidDataException(Lang.Text("1 MiB 초과 · 텍스트 비교 생략","Over 1 MiB · Text comparison skipped"));
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),true);
        var text=reader.ReadToEnd();
        if(text.Contains('\0')) throw new InvalidDataException(Lang.Text("바이너리 파일","Binary file"));
        return text;
    }

    void Materialize(Blob blob,Stream target)
    {
        if(blob.Revision==null) throw new InvalidDataException("Hash-only review");
        target.Write(git.Content(blob.Revision,32*1024*1024));
    }

    string ReadText(Blob blob)
    {
        if(blob.Revision==null || blob.Size>1024*1024) throw new InvalidDataException("Text unavailable");
        using var stream=new MemoryStream(git.Content(blob.Revision,1024*1024));
        return ReadStream(stream);
    }

    FileDiff Describe(Selection selected,Blob? before,Options opts,Blob? after,int context=3)
    {
        string file=selected.Path;
        string item=selected.Hash==null?"deleted":before==null?"added":"modified";
        if(before is {Revision:null})
            return new(file,item,"digest",Notice:Lang.Text("이전 미커밋 상태는 해시만 저장했습니다. Git HEAD와 비교하세요.","Only the dirty file hash was recorded. Compare against Git HEAD."));
        bool excel=Path.GetExtension(file).Equals(".xlsx",StringComparison.OrdinalIgnoreCase);
        try
        {
            if(excel)
            {
                const int limit=32*1024*1024;
                if(before?.Size>limit || selected.Size>limit) throw new InvalidDataException(Lang.Text("Excel 32 MiB 초과","Excel file exceeds 32 MiB"));
                using var old=new MemoryStream();
                if(before!=null) { Materialize(before,old); old.Position=0; }
                using Stream? current=after!=null ? new MemoryStream() : selected.Hash!=null ? File.OpenRead(Source(file)) : null;
                if(after!=null) { Materialize(after,current!); current!.Position=0; }
                var cells=WorkbookDiff.Compare(before==null?null:old,current,opts.Key,opts.IgnoreStyle);
                var rows=cells.Where(c=>!c.Kind.StartsWith("sheet-") && (opts.Key==null || c.Key!=null))
                    .GroupBy(c=>(c.Sheet,Row:c.Key??new string((c.AfterAddress??c.BeforeAddress!).Where(char.IsDigit).ToArray())))
                    .Select(g=>g.First().RowChange).ToArray();
                return new(file,item,"excel",Cells:cells,Rows:new(rows.Count(r=>r=="row-added"),
                    rows.Count(r=>r=="row-deleted"),rows.Count(r=>r==null)));
            }
            if(before?.Size>1024*1024 || selected.Size>1024*1024) throw new InvalidDataException(Lang.Text("텍스트 1 MiB 초과","Text exceeds 1 MiB"));
            var a=before==null?"":ReadText(before);
            var b=selected.Hash==null?"":after==null?Text(Source(file)):ReadText(after);
            if(opts.Structured && Path.GetExtension(file).ToLowerInvariant() is ".json" or ".xml")
            {
                bool xml=file.EndsWith(".xml",StringComparison.OrdinalIgnoreCase);
                try
                {
                    var changes=StructuredChanges(before==null?null:a,selected.Hash==null?null:b,xml);
                    return new(file,item,xml?"xml":"json",Properties:changes);
                }
                catch(Exception e) when(e is System.Text.Json.JsonException or XmlException)
                { throw new IOException(Lang.Text("구조 분석 실패: ","Structured comparison failed: ")+file,e); }
            }
            var edits=Edits(Lines(a),Lines(b));
            return new(file,item,"text",edits.Count(l=>l.Op=='+'),edits.Count(l=>l.Op=='-'),
                opts.Stat?null:Unified(file,item,edits,context),Notice:a==b?Lang.Text("줄 변경 없음 (인코딩 또는 빈 파일)","No line changes (encoding or empty file)"):null);
        }
        catch(Exception e) when(e is InvalidDataException or DecoderFallbackException or XmlException)
        {
            return new(file,item,excel?"unsupported-excel":"binary",Notice:excel?e.Message:Lang.Text("바이너리 또는 대용량 파일","Binary or large file"));
        }
    }

    object RenderDiff(Selection[] selected,Dictionary<string,Blob> basis,Options opts,object summary,string head,string? reviewed,
        Dictionary<string,Blob>? target=null)
    {
        if(opts.FileIndex is int index)
        {
            if(index<1 || index>selected.Length) throw new ArgumentException(Lang.Text("--file-index는 1부터 변경 파일 수까지입니다.","--file-index must be between 1 and the number of changed files."));
            selected=[selected[index-1]];
            summary=new {total=1,index};
        }
        var result=BuildDiff(selected,basis,opts,summary,head,reviewed,target);
        if(opts.Output==null) return result;
        var path=Plain(opts.Output);
        if(Inside(path,Home) || path.Split(Path.DirectorySeparatorChar).Contains(".git",StringComparer.OrdinalIgnoreCase) || Path.GetFileName(path).Contains(':'))
            throw new IOException(Lang.Text("AgentSlate 설치 폴더 또는 Git 내부에 출력할 수 없습니다.","Cannot write output inside the AgentSlate installation or Git metadata."));
        var bytes=result is ConsoleText content?Encoding.UTF8.GetBytes(content.Value):System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result,Json);
        using var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(bytes);
        return new {output=path,bytes=bytes.Length,files=selected.Length};
    }

    object BuildDiff(Selection[] selected,Dictionary<string,Blob> basis,Options opts,object summary,string head,string? reviewed,
        Dictionary<string,Blob>? target)
    {
        string? key=null;
        if(opts.Limit!=null)
        {
            key=HashText(System.Text.Json.JsonSerializer.Serialize(new {version=typeof(Store).Module.ModuleVersionId,Lang.English,
                head,reviewed,opts.Since,opts.Key,opts.IgnoreStyle,opts.StyleSummary,opts.Structured,opts.Stat,opts.ByDirectory,
                files=selected.Select(f=>new {f.Path,f.Hash,before=basis.GetValueOrDefault(f.Path)?.Hash})}));
        }
        var files=new List<FileDiff>();
        foreach(var f in selected)
        {
            var detail=Describe(f,basis.GetValueOrDefault(f.Path),opts,target?.GetValueOrDefault(f.Path));
            if(target==null && f.Code!="" && f.Hash!=null && Inspect(f.Path).Hash!=f.Hash) throw new IOException(Lang.Text("비교 중 파일 변경: ","File changed during comparison: ")+f.Path);
            files.Add(detail);
        }
        var stats=new {insertions=files.Sum(f=>f.Insertions??0),deletions=files.Sum(f=>f.Deletions??0),
            cells=files.Sum(f=>f.Cells?.Count(c=>!c.Kind.StartsWith("sheet-"))??0),
            folders=files.GroupBy(f=>FolderOf(f.Path)).Select(g=>new {path=g.Key,count=g.Count(),
                insertions=g.Sum(f=>f.Insertions??0),deletions=g.Sum(f=>f.Deletions??0)}),
            binary=files.Count(f=>f.Notice!=null && f.Kind!="text")};
        if(opts.TotalsOnly)
            return new {stats=new {files=files.Count,stats.insertions,stats.deletions,stats.binary,stats.cells}};
        if(opts.Summary || opts.ByDirectory && opts.Json && opts.Limit==null)
            return new {head,summary,stats};
        if(opts.Json && opts.Limit==null)
        {
            if(opts.Stat) return new {project=Root,head,baseRevision=reviewed??head,sinceReview=opts.Since,
                summary,stats,files=files.Select((f,i)=>new {index=opts.FileIndex??i+1,f.Path,f.Item,f.Kind,f.Insertions,f.Deletions,cells=f.Cells?.Count,f.Rows,properties=f.Properties?.Count,f.Notice})};
            return new {project=Root,head,baseRevision=reviewed??head,sinceReview=opts.Since,summary,stats,files};
        }
        StringBuilder result=new();
        if(!opts.ByDirectory) foreach(var f in files)
        {
            if(opts.Stat || f.Kind!="text" || f.Notice!=null)
                result.AppendLine($"{f.Item} {f.Path} | "+(f.Notice??(f.Rows!=null?$"{f.Cells!.Count} cells, rows +{f.Rows.Added} -{f.Rows.Deleted} ~{f.Rows.Modified}":
                    f.Properties!=null?$"{f.Properties.Count} properties":$"+{f.Insertions} -{f.Deletions}")));
            if(!opts.Stat)
            {
                result.Append(f.Patch);
                if(f.Properties!=null)
                    foreach(var p in f.Properties) result.AppendLine(System.Text.Json.JsonSerializer.Serialize(p,Json));
                if(f.Cells!=null)
                {
                    if(opts.StyleSummary)
                        foreach(var line in WorkbookDiff.StyleSummary(f.Cells)) result.AppendLine(line);
                    else
                    {
                        Dictionary<string,int>? styles=opts.Since==null?null:new();
                        foreach(var c in f.Cells) result.AppendLine(c.Display(styles));
                    }
                }
            }
        }
        if(opts.Stat && files.Any(f=>f.Kind=="text" && f.Path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)))
            result.AppendLine(Lang.Text("JSON 반복 행은 줄 정렬에 따라 추가·삭제 수가 커질 수 있습니다. 속성 비교: diff --structured --json FILE","Repeated JSON rows can inflate line counts depending on alignment. Compare properties with diff --structured --json FILE"));
        if(opts.Stat) foreach(var folder in stats.folders) result.AppendLine($"{folder.path}/ | {folder.count} files +{folder.insertions} -{folder.deletions}");
        if(opts.Stat) result.AppendLine($"{files.Count} files, +{stats.insertions} -{stats.deletions}, {stats.cells} cells, {stats.binary} skipped");
        var text=result.ToString();
        if(opts.Limit is not int limit) return new ConsoleText(text);
        return DiffPage(text,opts,head,key!);
    }

    static object DiffPage(string text,Options opts,string head,string key)
    {
        int limit=opts.Limit!.Value;
        var digest=HashText(key+HashText(text));
        int start=0;
        if(opts.Cursor!=null && (opts.Cursor.Split(':') is not [var hash,var offset] || hash!=digest ||
            !int.TryParse(offset,out start) || start<0 || start>=text.Length || char.IsLowSurrogate(text[start])))
            throw new IOException(Lang.Text("비교 내용이 변경되었거나 잘못된 커서입니다. 첫 페이지부터 다시 확인하세요.","Comparison changed or cursor invalid. Start from the first page."));
        int end=start+Math.Min(limit,text.Length-start);
        if(end<text.Length && char.IsLowSurrogate(text[end])) end--;
        string? next=end<text.Length ? $"{digest}:{end}" : null;
        string page=text[start..end];
        if(opts.Json) return new {head,text=page,next};
        return new ConsoleText(next==null ? page : page+(Lang.English ? $"\n[More] --limit {limit} --cursor {next}\n" : $"\n[계속] --limit {limit} --cursor {next}\n"));
    }
}

