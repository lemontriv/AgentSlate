using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

static class EditCleanup
{
    // Only registered files in the current user's temp directory are eligible.
    // The marker cannot supply a path, and recovery backups are never registered.
    record Receipt(string Original,string Saved,bool HasBaseline);
    // Each installation owns its receipts and scan interval. Leave legacy receipts unclaimed.
    static readonly string Installation=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Store.Home.ToUpperInvariant())))[..32];
    static string Index=>Path.Combine(Path.GetTempPath(),"Slate-Edits",Installation);
    static string Marker(string draft)=>Path.Combine(Index,Path.GetFileName(draft)+".json");

    static void TryMaintenance(Action work)
    {
        try { work(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Maintenance must never turn a successful edit into a failed command.
        }
    }

    internal static void Register(string draft,string hash,bool baseline)=>
        TryMaintenance(()=>Store.Write(Marker(draft),new Receipt(hash,hash,baseline)));

    internal static void Applied(string draft,string original,string saved)=>TryMaintenance(()=>
    {
        var marker=Marker(draft);
        var receipt=Store.Read<Receipt>(marker);
        if(receipt.Original==original) Store.Write(marker,receipt with {Saved=saved},true);
    });

    internal static void Sweep(bool startup=false)=>TryMaintenance(()=>
    {
        var now=DateTime.UtcNow;
        var stamp=Path.Combine(Index,"last-scan");
        if(!Directory.Exists(Index) || (!startup && File.GetLastWriteTimeUtc(stamp)>now.AddDays(-1))) return;
        Store.Plain(Index);
        using var gate=File.Open(Store.Plain(stamp),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        foreach(var marker in Directory.EnumerateFiles(Index,"Slate-*.json"))
            TryMaintenance(()=>Collect(marker,now.AddDays(-7)));
        File.SetLastWriteTimeUtc(gate.SafeFileHandle,now);
    });

    static void Collect(string marker,DateTime cutoff)
    {
        var name=Path.GetFileNameWithoutExtension(marker);
        if(!Regex.IsMatch(name,@"\ASlate-[a-f0-9]{32}-[A-F0-9]{32}(?:\.[^.]+)?\z") ||
            File.GetLastWriteTimeUtc(marker)>cutoff || new FileInfo(marker).Length>1024) return;
        var draft=Path.Combine(Path.GetTempPath(),name);
        var receipt=Store.Read<Receipt>(marker);
        // Lock both files through verification and removal. An editor or active apply
        // holding either one defers the whole pair until the next sweep.
        using var copy=Open(draft);
        using var basis=receipt.HasBaseline?Open(draft+".base"):null;
        if(File.GetLastWriteTimeUtc(marker)>cutoff || !Matches(copy,receipt.Saved,cutoff) || !Matches(basis,receipt.Original,cutoff)) return;
        if(copy!=null && !Remove(copy)) return;
        if(basis!=null && !Remove(basis)) return;
        File.Delete(marker);
    }

    static bool Matches(FileStream? file,string hash,DateTime cutoff)=>file==null ||
        (File.GetLastWriteTimeUtc(file.SafeFileHandle)<=cutoff && AtomicSwap.Digest(file)==hash);

    // Delete by the verified handle, never by reopening the path after a hash check.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,
        uint disposition,uint flags,IntPtr template);

    [DllImport("kernel32.dll")]
    static extern bool SetFileInformationByHandle(SafeFileHandle file,int infoClass,ref int info,uint size);

    static FileStream? Open(string path)
    {
        const uint readDelete=0x80010000,openExisting=3,openReparsePoint=0x00200000;
        var handle=CreateFile(Store.Plain(path),readDelete,0,IntPtr.Zero,openExisting,openReparsePoint,IntPtr.Zero);
        if(!handle.IsInvalid) return new FileStream(handle,FileAccess.Read);
        int error=Marshal.GetLastWin32Error();
        handle.Dispose();
        if(error==2) return null;
        throw new IOException(Lang.Text("편집 사본 사용 중","Edit copy in use"));
    }

    static bool Remove(FileStream file)
    {
        const int fileDispositionInfo=4;
        int delete=1;
        return SetFileInformationByHandle(file.SafeFileHandle,fileDispositionInfo,ref delete,sizeof(int));
    }
}
