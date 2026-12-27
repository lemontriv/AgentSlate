// All writers and readers using the project gate share one atomic pending.json.
sealed class PendingStore(string repo,string prefs)
{
    internal FileStream Gate(bool readOnly)
    {
        var started=Environment.TickCount64;
        while(true)
        {
            try
            {
                string path=Store.Plain(Path.Combine(repo,"write.lock"));
                if(readOnly && File.Exists(path)) return File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                return File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            }
            catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33)
            {
                if(Environment.TickCount64-started>=2000)
                    throw new IOException(Lang.Text("다른 작업이 저장소를 사용 중입니다. 잠시 후 같은 명령을 다시 실행하세요.","Another task is using the repository. Retry this command shortly."),ex.HResult);
                Thread.Sleep(100);
            }
        }
    }
    internal Settings Load()=>File.Exists(prefs)?Store.Read<Settings>(prefs):new();
    internal void Save(Settings state)=>Store.Write(prefs,state,true);
    internal string Version()=>File.Exists(prefs)?Store.HashFile(prefs):"";

}
