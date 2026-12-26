using Renci.SshNet;
using Renci.SshNet.Sftp;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Entry = MsSftp.MainForm.Entry;

namespace MsSftp;

// A bounded, copy-only plan. A directory is always emitted before its children.
internal static class FolderTransfer
{
    internal const int MaxDepth=64;
    internal record Item(string Local,string Remote,bool Directory,long Size=0,bool Overwrite=false);
    const string Unsafe="資料夾含有不安全的名稱、連結或特殊檔案，已停止。";
    const string Limit="資料夾傳輸超過項目數或深度限制。";
    const string Exists="資料夾傳輸的目的項目已存在，不會合併或覆寫。";
    static IOException Error(string key)=>new(I18n.T(key));
    internal static List<Item> Plan(IEnumerable<Entry> roots,string localBase,string remoteBase,bool up,
        Func<string,IEnumerable<Entry>> children,CancellationToken ct,int limit)
    {
        var result=new List<Item>();
        // Windows may be case insensitive even on a case-sensitive remote host.
        var localNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remoteNames=new HashSet<string>(StringComparer.Ordinal);
        foreach(var root in roots) Visit(root,localBase,remoteBase,0);
        return result;
        void Visit(Entry e,string localParent,string remoteParent,int depth)
        {
            ct.ThrowIfCancellationRequested();
            if(depth>MaxDepth||result.Count>=limit)throw Error(Limit);
            if(!MainForm.SafeWindowsName(e.Name)||SecurityHardening.Suspicious(e.Name)||(!e.Directory&&!e.Regular))throw Error(Unsafe);
            string local=Path.Combine(localParent,e.Name),remote=TransferEngine.JoinRemote(remoteParent,e.Name);
            if(!string.Equals(e.Path,up?local:remote,up?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))throw Error(Unsafe);
            if(!localNames.Add(local)||!remoteNames.Add(remote))throw Error(Unsafe);
            result.Add(new(local,remote,e.Directory,e.Size));
            if(e.Directory)foreach(var child in children(up?local:remote))Visit(child,local,remote,depth+1);
        }
    }
    internal static void CheckLocal(string path,bool directory)
    {
        path=SafeMove.RequireLocalDisk(path);
        var ancestors=new Stack<string>();
        for(var p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))ancestors.Push(p);
        foreach(string p in ancestors){
            var a=File.GetAttributes(p);
            if((a&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)throw Error(Unsafe);
        }
        var leaf=File.GetAttributes(path);
        if((leaf&FileAttributes.ReparsePoint)!=0||((leaf&FileAttributes.Directory)!=0)!=directory)throw Error(Unsafe);
    }
    // SSH.NET GetAttributes canonicalises with REALPATH first, so it can hide a
    // symlink. Inspect each path component in its parent's directory listing.
    // The async enumerator avoids materialising unbounded server responses.
    internal static IEnumerable<ISftpFile> RemoteEntries(SftpClient client,string path,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var iterator=client.ListDirectoryAsync(path,deadline.Token).GetAsyncEnumerator(deadline.Token);
        int count=0,raw=0;long chars=0;
        try{
            while(iterator.MoveNextAsync().AsTask().GetAwaiter().GetResult()){
                ct.ThrowIfCancellationRequested();var entry=iterator.Current;
                if(++raw>TransferBudget.DirectoryLimit+2 || entry.Name.Length>1024 || entry.FullName.Length>4096 ||
                    (chars+=entry.Name.Length+entry.FullName.Length)>2*1024*1024)throw Error(Limit);
                if(entry.Name is "." or "..")continue;
                if(++count>TransferBudget.DirectoryLimit)throw Error(Limit);
                yield return entry;
            }
        }finally{iterator.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    }
    static ISftpFile? FindRemote(SftpClient client,string parent,string name,CancellationToken ct)
    {
        ISftpFile? found=null;
        foreach(var entry in RemoteEntries(client,parent,ct))if(entry.Name==name){if(found!=null)throw Error(Unsafe);found=entry;}
        return found;
    }
    internal static void CheckRemote(SftpClient client,string path,bool directory,CancellationToken ct)
    {
        if(!path.StartsWith('/')||path.Contains("//",StringComparison.Ordinal))throw Error(Unsafe);
        if(path=="/"){if(!directory||!client.GetAttributes("/").IsDirectory)throw Error(Unsafe);return;}
        var parts=path[1..].Split('/');string parent="/";
        if(parts.Length>256)throw Error(Limit);
        for(int i=0;i<parts.Length;i++){
            ct.ThrowIfCancellationRequested();string name=parts[i];
            if(name is "" or "." or "..")throw Error(Unsafe);
            var entry=FindRemote(client,parent,name,ct);
            bool expectDir=i<parts.Length-1||directory;
            if(entry==null||entry.IsSymbolicLink||(expectDir?!entry.IsDirectory:!entry.IsRegularFile))throw Error(Unsafe);
            parent=TransferEngine.JoinRemote(parent,name);
        }
    }
    internal static bool RemoteExists(SftpClient client,string path,CancellationToken ct)=>RemoteEntries(client,RemoteParent(path),ct).Any(e=>e.Name.Equals(path[(path.LastIndexOf('/')+1)..],StringComparison.OrdinalIgnoreCase));
    static string RemoteParent(string path)=>path[..Math.Max(1,path.LastIndexOf('/'))];
    // Only paths found during the scan may be replaced by this queue.
    // Descendants of a missing directory cannot already exist.
    static void InspectDestinations(List<Item> plan,string localBase,string remoteBase,bool up,
        Func<Item,bool> inspect,CancellationToken ct)
    {
        var present=new HashSet<string>(up?StringComparer.Ordinal:StringComparer.OrdinalIgnoreCase){up?(remoteBase=="/"?"/":remoteBase.TrimEnd('/')):Path.TrimEndingDirectorySeparator(localBase)};
        for(int i=0;i<plan.Count;i++){
            ct.ThrowIfCancellationRequested();var item=plan[i];
            string parent=up?RemoteParent(item.Remote):Path.GetDirectoryName(item.Local)!;
            if(!present.Contains(parent)||!inspect(item))continue;
            plan[i]=item with {Overwrite=true};
            if(item.Directory)present.Add(up?item.Remote:item.Local);
        }
    }
    internal static bool CheckLocalDestination(string path,bool directory,bool overwrite)
    {
        CheckLocal(Path.GetDirectoryName(path)!,true);
        if(!LocalExists(path))return false;
        if(!overwrite)throw Error(Exists);
        CheckLocal(path,directory);
        return true;
    }
    internal static bool CheckRemoteDestination(SftpClient c,string path,bool directory,bool overwrite,CancellationToken ct)
    {
        CheckRemote(c,RemoteParent(path),true,ct);
        string name=path[(path.LastIndexOf('/')+1)..];
        var matches=RemoteEntries(c,RemoteParent(path),ct).Where(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length==0)return false;
        if(matches.Length!=1||matches[0].Name!=name)throw Error(Exists);
        var entry=matches[0];
        if(!overwrite)throw Error(Exists);
        if(entry.IsSymbolicLink||(directory?!entry.IsDirectory:!entry.IsRegularFile))throw Error(Unsafe);
        return true;
    }
    internal static bool CheckRemoteDestination(RemoteConnection remote,string path,bool directory,bool overwrite,CancellationToken ct)
    {
        string parent=RemoteParent(path),name=path[(path.LastIndexOf('/')+1)..];
        remote.CheckFolderPath(parent,true,ct);
        var matches=remote.FolderEntries(parent,ct).Where(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)).ToList();
        if(matches.Count==0)return false;
        if(!overwrite)throw Error(Exists);
        if(matches.Count!=1||matches[0].Name!=name||matches[0].Directory!=directory||(!directory&&!matches[0].Regular))throw Error(Unsafe);
        remote.CheckFolderPath(path,directory,ct);
        if(!directory&&!remote.SupportsReplace)throw Error("此協定不支援安全覆寫遠端檔案。");
        return true;
    }
    internal static List<Item> Prepare(ServerSettings settings,IReadOnlyList<Entry> roots,string localBase,string remoteBase,bool up,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();using var c=settings.Connect();
        CheckLocal(localBase,true);CheckRemote(c,remoteBase,true,ct);
        IEnumerable<Entry> Children(string path)
        {
            ct.ThrowIfCancellationRequested();
            if(up){
                CheckLocal(path,true);
                foreach(var f in new DirectoryInfo(path).EnumerateFileSystemInfos()){
                    ct.ThrowIfCancellationRequested();
                    if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw Error(Unsafe);
                    yield return new(f.Name,f.FullName,f is DirectoryInfo,f is FileInfo file?file.Length:0,f is FileInfo);
                }
            }else{
                CheckRemote(c,path,true,ct);
                foreach(var f in RemoteEntries(c,path,ct)){
                    ct.ThrowIfCancellationRequested();
                    if(f.Name is "." or "..")continue;
                    if(f.IsSymbolicLink)throw Error(Unsafe);
                    yield return new(f.Name,TransferEngine.JoinRemote(path,f.Name),f.IsDirectory,f.Length,f.IsRegularFile);
                }
            }
        }
        var plan=Plan(roots,localBase,remoteBase,up,Children,ct,Math.Min(100000,TransferBudget.DirectoryLimit));
        foreach(var root in roots){
            ct.ThrowIfCancellationRequested();
            if(up)CheckLocal(root.Path,root.Directory);
            else CheckRemote(c,root.Path,root.Directory,ct);
        }
        InspectDestinations(plan,localBase,remoteBase,up,item=>up?CheckRemoteDestination(c,item.Remote,item.Directory,true,ct):CheckLocalDestination(item.Local,item.Directory,true),ct);
        return plan;
    }
    internal static List<Item> Prepare(RemoteConnection remote,IReadOnlyList<Entry> roots,string localBase,string remoteBase,bool up,CancellationToken ct)
    {
        CheckLocal(localBase,true);remote.CheckFolderPath(remoteBase,true,ct);
        IEnumerable<Entry> Children(string path){ct.ThrowIfCancellationRequested();if(!up){remote.CheckFolderPath(path,true,ct);foreach(var e in remote.FolderEntries(path,ct))yield return e;yield break;}CheckLocal(path,true);foreach(var f in new DirectoryInfo(path).EnumerateFileSystemInfos()){ct.ThrowIfCancellationRequested();if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw Error(Unsafe);yield return new(f.Name,f.FullName,f is DirectoryInfo,f is FileInfo file?file.Length:0,f is FileInfo);}}
        var plan=Plan(roots,localBase,remoteBase,up,Children,ct,Math.Min(100000,TransferBudget.DirectoryLimit));
        foreach(var root in roots){ct.ThrowIfCancellationRequested();if(up)CheckLocal(root.Path,root.Directory);else remote.CheckFolderPath(root.Path,root.Directory,ct);}
        InspectDestinations(plan,localBase,remoteBase,up,item=>up?CheckRemoteDestination(remote,item.Remote,item.Directory,true,ct):CheckLocalDestination(item.Local,item.Directory,true),ct);
        return plan;
    }
    internal static void CheckAndCreate(RemoteConnection remote,Item item,bool up,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(up){
            CheckLocal(item.Local,item.Directory);
            bool exists=CheckRemoteDestination(remote,item.Remote,item.Directory,item.Overwrite,ct);
            if(item.Directory&&!exists){remote.CreateFolder(item.Remote,ct);remote.CheckFolderPath(item.Remote,true,ct);}
        }else{
            remote.CheckFolderPath(item.Remote,item.Directory,ct);
            bool exists=CheckLocalDestination(item.Local,item.Directory,item.Overwrite);
            if(item.Directory&&!exists){MakeLocalDirectory(item.Local);CheckLocal(item.Local,true);}
        }
        ct.ThrowIfCancellationRequested();
    }
    internal static bool LocalExists(string path)
    {
        path=SafeMove.RequireLocalDisk(path);
        try{_ = File.GetAttributes(path);return true;}catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="CreateDirectoryW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool CreateNewDirectory(string path,IntPtr security);
    internal static void MakeLocalDirectory(string path)
    {
        path=SafeMove.RequireLocalDisk(path);
        CheckLocal(Path.GetDirectoryName(path)!,true);
        if(!CreateNewDirectory(SecurityHardening.ExtendedPath(path),IntPtr.Zero))throw new IOException(I18n.T("無法建立目的資料夾。"),new Win32Exception(Marshal.GetLastWin32Error()));
    }
    // Recheck before each job. A hostile concurrent filesystem mutation can still race
    // the path-based SFTP/Windows APIs; never delete source directories or roll back trees.
    internal static void CheckAndCreate(ServerSettings settings,Item item,bool up,CancellationToken ct)
    {
        using var c=settings.Connect();CheckAndCreate(c,item,up,ct);
    }
    internal static void CheckAndCreate(SftpClient c,Item item,bool up,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(up){
            CheckLocal(item.Local,item.Directory);
            bool exists=CheckRemoteDestination(c,item.Remote,item.Directory,item.Overwrite,ct);
            if(item.Directory&&!exists){c.CreateDirectory(item.Remote);CheckRemote(c,item.Remote,true,ct);}
        }else{
            CheckRemote(c,item.Remote,item.Directory,ct);
            bool exists=CheckLocalDestination(item.Local,item.Directory,item.Overwrite);
            if(item.Directory&&!exists){MakeLocalDirectory(item.Local);CheckLocal(item.Local,true);}
        }
        ct.ThrowIfCancellationRequested();
    }
}
