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
    internal record Item(string Local,string Remote,bool Directory,long Size=0);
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
        var a=File.GetAttributes(path);
        if((a&FileAttributes.ReparsePoint)!=0||((a&FileAttributes.Directory)!=0)!=directory)throw Error(Unsafe);
        for(var p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p)){
            a=File.GetAttributes(p);
            if((a&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)throw Error(Unsafe);
        }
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
    internal static bool RemoteExists(SftpClient client,string path,CancellationToken ct)=>FindRemote(client,RemoteParent(path),path[(path.LastIndexOf('/')+1)..],ct)!=null;
    static string RemoteParent(string path)=>path[..Math.Max(1,path.LastIndexOf('/'))];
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
            if(up){CheckLocal(root.Path,root.Directory);if(RemoteExists(c,TransferEngine.JoinRemote(remoteBase,root.Name),ct))throw Error(Exists);}
            else{CheckRemote(c,root.Path,root.Directory,ct);if(LocalExists(Path.Combine(localBase,root.Name)))throw Error(Exists);}
        }
        return plan;
    }
    internal static List<Item> Prepare(RemoteConnection remote,IReadOnlyList<Entry> roots,string localBase,string remoteBase,bool up,CancellationToken ct)
    {
        CheckLocal(localBase,true);remote.CheckFolderPath(remoteBase,true,ct);
        IEnumerable<Entry> Children(string path){ct.ThrowIfCancellationRequested();if(!up){remote.CheckFolderPath(path,true,ct);foreach(var e in remote.FolderEntries(path,ct))yield return e;yield break;}CheckLocal(path,true);foreach(var f in new DirectoryInfo(path).EnumerateFileSystemInfos()){ct.ThrowIfCancellationRequested();if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw Error(Unsafe);yield return new(f.Name,f.FullName,f is DirectoryInfo,f is FileInfo file?file.Length:0,f is FileInfo);}}
        var plan=Plan(roots,localBase,remoteBase,up,Children,ct,Math.Min(100000,TransferBudget.DirectoryLimit));
        foreach(var root in roots){ct.ThrowIfCancellationRequested();if(up){CheckLocal(root.Path,root.Directory);if(remote.FolderEntries(remoteBase,ct).Any(x=>string.Equals(x.Name,root.Name,StringComparison.OrdinalIgnoreCase)))throw Error(Exists);}else{remote.CheckFolderPath(root.Path,root.Directory,ct);if(LocalExists(Path.Combine(localBase,root.Name)))throw Error(Exists);}}
        return plan;
    }
    internal static void CheckAndCreate(RemoteConnection remote,Item item,bool up,CancellationToken ct){
        ct.ThrowIfCancellationRequested();if(up){CheckLocal(item.Local,item.Directory);string parent=RemoteParent(item.Remote);remote.CheckFolderPath(parent,true,ct);if(remote.FolderEntries(parent,ct).Any(x=>string.Equals(x.Name,item.Remote[(item.Remote.LastIndexOf('/')+1)..],StringComparison.OrdinalIgnoreCase)))throw Error(Exists);if(item.Directory){remote.CreateFolder(item.Remote,ct);remote.CheckFolderPath(item.Remote,true,ct);}}else{remote.CheckFolderPath(item.Remote,item.Directory,ct);CheckLocal(Path.GetDirectoryName(item.Local)!,true);if(LocalExists(item.Local))throw Error(Exists);if(item.Directory){MakeLocalDirectory(item.Local);CheckLocal(item.Local,true);}}ct.ThrowIfCancellationRequested();
    }
    internal static bool LocalExists(string path)
    {
        try{_ = File.GetAttributes(path);return true;}catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="CreateDirectoryW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool CreateNewDirectory(string path,IntPtr security);
    internal static void MakeLocalDirectory(string path)
    {
        if(!CreateNewDirectory(path,IntPtr.Zero))throw new IOException(I18n.T("無法建立目的資料夾。"),new Win32Exception(Marshal.GetLastWin32Error()));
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
            CheckLocal(item.Local,item.Directory);CheckRemote(c,RemoteParent(item.Remote),true,ct);
            if(RemoteExists(c,item.Remote,ct))throw Error(Exists);
            if(item.Directory){c.CreateDirectory(item.Remote);CheckRemote(c,item.Remote,true,ct);}
        }else{
            CheckRemote(c,item.Remote,item.Directory,ct);CheckLocal(Path.GetDirectoryName(item.Local)!,true);
            if(LocalExists(item.Local))throw Error(Exists);
            if(item.Directory){MakeLocalDirectory(item.Local);CheckLocal(item.Local,true);}
        }
        ct.ThrowIfCancellationRequested();
    }
}
