using System.Text;

static class ThreeWayMerge
{
    internal const int AtomicTextLimit=1024*1024;
    internal record AtomicEdit(int Start,int End,string Text);

    internal static IEnumerable<AtomicEdit> AtomicChanges(string[] original,string text)=>
        AtomicChanges(Edits(original,Lines(text)));

    internal static IEnumerable<AtomicEdit> AtomicChanges(List<Line> lines)
    {
        int pos=0,start=0;
        var replacement=new StringBuilder();
        foreach(var line in lines)
        {
            if(line.Op=='+') replacement.Append(line.Value);
            else if(line.Op=='-') pos++;
            else
            {
                if(start!=pos || replacement.Length!=0)
                {
                    yield return new(start,pos,replacement.ToString());
                    replacement.Clear();
                }
                start=++pos;
            }
        }
        if(start!=pos || replacement.Length!=0) yield return new(start,pos,replacement.ToString());
    }

    internal static string AtomicText(Stream stream)
    {
        if(stream.Length>AtomicTextLimit) throw new CliConflict(Lang.Text("자동 병합 범위 초과 (1 MiB)","Automatic merge limit exceeded (1 MiB)"));
        stream.Position=0;
        byte[] bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        try
        {
            var text=new UTF8Encoding(false,true).GetString(bytes);
            if(!text.Contains('\0')) return text;
        }
        catch(DecoderFallbackException) {}
        throw new CliConflict(Lang.Text("UTF-8 텍스트만 자동 병합할 수 있습니다.","Automatic merge requires UTF-8 text."));
    }

    internal static byte[] AtomicMerge(string basis,string proposed,string latest)
    {
        if(basis.StartsWith('\uFEFF')!=latest.StartsWith('\uFEFF') ||
           basis.StartsWith('\uFEFF')!=proposed.StartsWith('\uFEFF'))
            throw new CliConflict(Lang.Text("BOM 변경은 직접 검토하세요.","Review BOM changes manually."));
        var original=Lines(basis);
        // Compare both edit sets in baseline coordinates, without shifting later offsets.
        var edits=AtomicChanges(original,proposed).Concat(AtomicChanges(original,latest))
            .Distinct().OrderBy(e=>e.Start).ThenBy(e=>e.End);
        var result=new StringBuilder();
        int pos=0,lastStart=-1;
        foreach(var edit in edits)
        {
            bool insertion=edit.Start==edit.End;
            // A multi-line replacement can already contain an insertion at either
            // boundary. There is no unique ordering, even for equal inserted text.
            if(edit.Start<pos || edit.Start==lastStart || (insertion && lastStart>=0 && edit.Start==pos))
                throw new CliConflict((Lang.English ? $"Merge conflict at baseline line {edit.Start+1}" : $"자동 병합 충돌: 기준본 {edit.Start+1}행"));
            // A deletion in a run of equal lines has no unique location.
            if(edit.Text.Length==0 &&
               ((edit.Start>0 && original[edit.Start-1]==original[edit.End-1]) ||
                (edit.End<original.Length && original[edit.Start]==original[edit.End])))
                throw new CliConflict((Lang.English ? $"Ambiguous repeated line deletion at baseline line {edit.Start+1}" : $"반복 행 삭제 위치 불명확: 기준본 {edit.Start+1}행"));
            while(pos<edit.Start) result.Append(original[pos++]);
            result.Append(edit.Text);
            pos=edit.End;
            lastStart=edit.Start;
        }
        while(pos<original.Length) result.Append(original[pos++]);
        return Encoding.UTF8.GetBytes(result.ToString());
    }
}
