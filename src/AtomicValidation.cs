using System.Text;
using System.Text.Json;

static class AtomicValidation
{
    internal static void Check(string path,Stream candidate)
    {
        if(!CheckoutPolicy.ExplicitText(path)) return;
        candidate.Position=0;
        var ext=CheckoutPolicy.Extension(path);
        try
        {
            if(ext==".json")
            {
                using var document=JsonDocument.Parse(candidate,new JsonDocumentOptions { MaxDepth=128 });
                CheckJson(document.RootElement);
                return;
            }
            using var reader=new StreamReader(candidate,new UTF8Encoding(true,true),false,4096,true);
            int number=0;
            while(reader.ReadLine() is {} line)
            {
                number++;
                if(line.Contains('\0')) throw new CliConflict((Lang.English ? $"NUL in text (line {number})" : $"텍스트에 NUL 포함 ({number}행)"));
                if(ext is ".md" or ".txt") continue;
                var value=line.AsSpan().Trim();
                if(value.StartsWith("<<<<<<< ") || value.SequenceEqual("=======") || value.StartsWith(">>>>>>> "))
                    throw new CliConflict((Lang.English ? $"Unresolved merge marker (line {number})" : $"미해결 병합 표시 ({number}행)"));
                if(ext==".ini" && value.StartsWith("["))
                {
                    int end=value.IndexOf(']');
                    if(end<2 || value[1..end].Trim().IsEmpty)
                        throw new CliConflict((Lang.English ? $"Invalid INI section name or closing bracket (line {number})" : $"INI 섹션 이름 또는 닫는 괄호 오류 ({number}행)"));
                }
            }
        }
        catch(JsonException e)
        {
            throw new CliConflict((Lang.English ? $"Invalid JSON (line {e.LineNumber+1}, byte {e.BytePositionInLine+1})" : $"JSON 문법 오류 ({e.LineNumber+1}행, 바이트 {e.BytePositionInLine+1})"));
        }
        catch(Exception e) when(e is DecoderFallbackException or InvalidOperationException)
        {
            throw new CliConflict(Lang.Text("UTF-8 텍스트와 올바른 유니코드 문자를 사용하세요.","Use UTF-8 text with valid Unicode characters."));
        }
    }

    static void CheckJson(JsonElement value)
    {
        switch(value.ValueKind)
        {
            case JsonValueKind.Object:
                var names=new HashSet<string>(StringComparer.Ordinal);
                foreach(var property in value.EnumerateObject())
                {
                    if(!names.Add(property.Name)) throw new CliConflict(Lang.Text("JSON 객체에 중복 키가 있습니다.","Duplicate key in JSON object."));
                    CheckJson(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach(var item in value.EnumerateArray()) CheckJson(item);
                break;
            case JsonValueKind.String:
                // Force decoding: parsing alone can leave malformed UTF-8 in a string token.
                _=value.GetString();
                break;
        }
    }
}
