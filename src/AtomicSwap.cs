using System.Security.Cryptography;

sealed class RecoveryRequired(string message,Exception? cause=null):IOException(message,cause);

static class AtomicSwap
{
    internal static string Digest(Stream stream)
    {
        stream.Position=0;
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // File.Replace can displace a different file than the one whose handle we read.
    // Never restore over a later save: keep the actual displaced version for recovery.
    internal static void Install(string staged,string target,string before,string after)
    {
        var backup=Path.Combine(Path.GetDirectoryName(target)!,".slate-recovery-"+Guid.NewGuid().ToString("N")+".bak");
        bool installed=false;
        try
        {
            File.Replace(staged,target,backup);
            installed=true;
            using(var previous=File.OpenRead(backup))
                if(Digest(previous)!=before) throw new IOException(Lang.Text("교체 도중 외부 저장이 감지되었습니다.","An external save occurred during replacement."));
            using(var current=File.OpenRead(target))
                if(Digest(current)!=after) throw new IOException(Lang.Text("교체 후 파일이 변경되었습니다.","File changed after replacement."));
            File.Delete(backup);
        }
        catch(Exception e) when((e is IOException or UnauthorizedAccessException) && (installed || File.Exists(backup)))
        {
            throw new RecoveryRequired((Lang.English ? $"Check the replacement. Do not retry automatically. Pre-replacement copy: {backup} · {e.Message}" : $"교체 결과를 확인하세요. 자동 재시도 금지. 교체 직전 복구본: {backup} · {e.Message}"),e);
        }
    }
}
