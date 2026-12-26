using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;

namespace MsSftp;

// Initial packed mode: one local directory, Linux SSH exec + SFTP, copy only.
internal static class PackedTransfer
{
    const long MaxBytes=512L*1024*1024;
    internal const long MaxArchiveBytes=MaxBytes+64L*1024*1024;
    internal static bool Eligible(IReadOnlyList<FolderTransfer.Item> plan)
    {
        if(plan.Count<129||plan.Count>10001||!plan[0].Directory)return false;
        string prefix=plan[0].Local.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        long bytes=0;int files=0;
        foreach(var item in plan.Skip(1)){
            if(!item.Local.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return false;
            if(item.Directory)continue;
            long n=new FileInfo(item.Local).Length;if(n>1024*1024||n<0)return false;
            bytes+=n;if(bytes>MaxBytes)return false;files++;
        }
        return files>=128;
    }
    static string B64(string s)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    static string Quote(string s)=>"'"+s.Replace("'","'\"'\"'")+"'";
    static string Exec(ServerSettings settings,string script,string[] args,CancellationToken ct,bool probe=false)
    {
        ct.ThrowIfCancellationRequested();
        using var key=settings.OpenKey();
        using var client=new SshClient(settings.SshInfo(key));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(probe?TimeSpan.FromSeconds(25):TransferBudget.JobDeadline);
        client.ConnectionInfo.Timeout=TimeSpan.FromSeconds(probe?10:20);
        client.KeepAliveInterval=TimeSpan.FromSeconds(10);
        string? observed=null;
        client.HostKeyReceived+=(_,e)=>{observed="SHA256:"+Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');e.CanTrust=observed==settings.Fingerprint;};
        try{client.ConnectAsync(stop.Token).GetAwaiter().GetResult();}
        catch(Exception ex){if(observed!=null&&observed!=settings.Fingerprint)throw new HostKeyException(observed,settings.Fingerprint,ex);throw;}
        using var cmd=client.CreateCommand("python3 -I -c "+Quote("import base64;exec(base64.b64decode('"+B64(script)+"'))")+" "+string.Join(" ",args.Select(x=>Quote(B64(x)))));
        cmd.CommandTimeout=probe?TimeSpan.FromSeconds(15):TransferBudget.JobDeadline;
        async Task<string> Drain(Stream stream){try{using var m=new MemoryStream();byte[] b=new byte[256];while(true){int n=await stream.ReadAsync(b.AsMemory(),stop.Token);if(n==0)break;if(m.Length+n>4096)throw new IOException("Packed command output limit");m.Write(b,0,n);}return Encoding.UTF8.GetString(m.ToArray());}catch{stop.Cancel();throw;}}
        var running=cmd.ExecuteAsync(stop.Token);var stdout=Task.Run(()=>Drain(cmd.OutputStream));var stderr=Task.Run(()=>Drain(cmd.ExtendedOutputStream));
        Task.WhenAll(running,stdout,stderr).GetAwaiter().GetResult();ct.ThrowIfCancellationRequested();
        if(cmd.ExitStatus!=0)throw new IOException(I18n.T("封裝傳輸失敗；來源保留，暫存可能仍存在。"));
        return stdout.Result.Trim();
    }
    internal static bool Probe(ServerSettings settings,string parent,CancellationToken ct)
    {
        try{return Exec(settings,"import sys,os,ctypes,base64; assert sys.platform=='linux' and hasattr(ctypes.CDLL(None),'renameat2'); assert os.path.isdir(base64.b64decode(sys.argv[1])) and os.access(base64.b64decode(sys.argv[1]),os.W_OK); print('MSPACK1')",[parent],ct,probe:true)=="MSPACK1";}
        catch(HostKeyException){throw;}
        catch when(!ct.IsCancellationRequested){return false;}
    }
    internal record ManifestItem(string Name,long Size,string? Hash);
    internal static void CreateUploadArchive(IReadOnlyList<FolderTransfer.Item> plan,string archive,CancellationToken ct)
    {
        var root=plan[0];
        var manifest=new List<ManifestItem>();long total=0;
        using var output=new TransferBudget.Output(archive,-1,MaxArchiveBytes);
        using(var tar=new TarWriter(output,TarEntryFormat.Pax,leaveOpen:true)){
            foreach(var item in plan.Skip(1)){
                ct.ThrowIfCancellationRequested();FolderTransfer.CheckLocal(item.Local,item.Directory);
                string name=Path.GetRelativePath(root.Local,item.Local).Replace('\\','/');
                if(item.Directory){tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory,"data/"+name));manifest.Add(new(name,-1,null));continue;}
                using var file=new FileStream(item.Local,FileMode.Open,FileAccess.Read,FileShare.Read);
                long size=file.Length;total+=size;if(size>1024*1024||total>MaxBytes)throw new IOException("Packed size limit");
                string hash=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();file.Position=0;
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile,"data/"+name){DataStream=file});manifest.Add(new(name,size,hash));
            }
            using var m=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest));tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile,"manifest.json"){DataStream=m});
        }
        output.Complete();
    }
    internal static async Task Upload(ServerSettings settings,IReadOnlyList<FolderTransfer.Item> plan,long chunk,bool adaptive,TransferState state,CancellationToken ct)
    {
        var root=plan[0];string parent=Path.GetDirectoryName(root.Local)!;
        string remoteParent=root.Remote[..Math.Max(1,root.Remote.LastIndexOf('/'))];
        string id=".ms-sftp-pack-"+Guid.NewGuid().ToString("N");
        string work=Path.Combine(parent,id),remoteWork=TransferEngine.JoinRemote(remoteParent,id),archive=Path.Combine(work,"payload.tar"),remoteArchive=TransferEngine.JoinRemote(remoteWork,"payload.tar");
        bool localCreated=false,remoteCreated=false,completed=false;
        try{
            FolderTransfer.MakeLocalDirectory(work);localCreated=true;
            state.SetPhase(TransferPhase.Packing);
            TransferBudget.CheckFloor(archive);
            CreateUploadArchive(plan,archive,ct);
            TransferBudget.CheckFloor(archive);string digest;using(var f=File.OpenRead(archive))digest=Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
            remoteCreated=true; // mkdir may have succeeded even if the response is lost
            if(Exec(settings,"import os,sys,base64; os.umask(0o077); os.mkdir(os.fsdecode(base64.b64decode(sys.argv[1])),0o700); print('PRIVATE')",[remoteWork],ct)!="PRIVATE")throw new IOException("Cannot secure remote staging directory");
            // The helper checks the complete archive hash before extraction, independently of UI SHA settings.
            await TransferEngine.RunAsync(settings,archive,remoteArchive,true,chunk,false,state,ct,adaptive:adaptive,archiveVerifiedByHelper:true,maximumBytes:MaxArchiveBytes);
            state.SetPhase(TransferPhase.Unpacking);
            if(Exec(settings,Helper,[remoteWork,root.Remote,digest],ct)!="MSPACK1 OK")throw new IOException(I18n.T("封裝傳輸失敗；來源保留，暫存可能仍存在。"));
            completed=true;state.SetPhase(TransferPhase.Completed);
        }finally{
            if(localCreated&&remoteCreated&&!completed)state.Report(I18n.T("暫存檔可能仍存在：")+work, TransferEventKind.Cleanup);
            else if(localCreated){try{if(File.Exists(archive))SafeMove.DeleteLocalObject(archive,false);SafeMove.DeleteLocalObject(work,true);}catch{state.Report(I18n.T("暫存檔可能仍存在：")+work, TransferEventKind.Cleanup);}}
            if(remoteCreated){
                if(!completed)state.Report(I18n.T("暫存檔可能仍存在：")+remoteWork, TransferEventKind.Cleanup);
                else try{using var c=settings.Connect();if(c.Exists(remoteArchive))c.DeleteFile(remoteArchive);c.DeleteDirectory(remoteWork);}catch{state.Report(I18n.T("暫存檔可能仍存在：")+remoteWork, TransferEventKind.Cleanup);}
            }
        }
    }
    internal static bool EligibleDownload(IReadOnlyList<FolderTransfer.Item> plan)
    {
        return plan.Count<=10001 && plan.Count>=129 && plan[0].Directory && plan.Count(x=>!x.Directory)>=128 && plan.Where(x=>!x.Directory).All(x=>x.Size>=0&&x.Size<=1048576) && plan.Where(x=>!x.Directory).Sum(x=>x.Size)<=MaxBytes && plan.Skip(1).All(x=>x.Remote.StartsWith(plan[0].Remote+"/",StringComparison.Ordinal));
    }
    internal static async Task Download(ServerSettings settings,IReadOnlyList<FolderTransfer.Item> plan,long chunk,bool adaptive,TransferState state,CancellationToken ct)
    {
        var root=plan[0];string parent=Path.GetDirectoryName(root.Local)!;
        string id=".ms-sftp-pack-"+Guid.NewGuid().ToString("N");
        string work=Path.Combine(parent,id),remoteWork=TransferEngine.JoinRemote(root.Remote[..Math.Max(1,root.Remote.LastIndexOf('/'))],id);
        string archive=Path.Combine(work,"payload.tar"),remoteArchive=TransferEngine.JoinRemote(remoteWork,"payload.tar"),stage=Path.Combine(work,"tree");
        bool localCreated=false,remoteCreated=false,completed=false;
        try{
            FolderTransfer.CheckLocal(parent,true);FolderTransfer.MakeLocalDirectory(work);localCreated=true;
            remoteCreated=true; // mkdir may have succeeded even if the response is lost
            if(Exec(settings,"import os,sys,base64; os.umask(0o077); os.mkdir(os.fsdecode(base64.b64decode(sys.argv[1])),0o700); print('PRIVATE')",[remoteWork],ct)!="PRIVATE")throw new IOException("Cannot secure remote staging directory");
            state.SetPhase(TransferPhase.Packing);
            string digest=Exec(settings,DownloadHelper,[root.Remote,remoteWork],ct);
            if(digest.Length!=64||!digest.All(Uri.IsHexDigit))throw new IOException("Invalid archive digest");
            using(var c=settings.Connect()){var a=c.GetAttributes(remoteArchive);if(!a.IsRegularFile||a.Size<0||a.Size>MaxArchiveBytes)throw new IOException("Packed archive limit");}
            await TransferEngine.RunAsync(settings,archive,remoteArchive,false,chunk,false,state,ct,adaptive:adaptive,archiveVerifiedByHelper:true,maximumBytes:MaxArchiveBytes);
            state.SetPhase(TransferPhase.Unpacking);
            ExtractDownload(archive,stage,root.Local,plan,digest,ct,state);
            completed=true;state.SetPhase(TransferPhase.Completed);
        }finally{
            if(localCreated){try{if(File.Exists(archive))SafeMove.DeleteLocalObject(archive,false);SafeMove.DeleteLocalObject(work,true);}catch{state.Report(I18n.T("暫存檔可能仍存在：")+work, TransferEventKind.Cleanup);}}
            if(remoteCreated){
                if(!completed)state.Report(I18n.T("暫存檔可能仍存在：")+remoteWork, TransferEventKind.Cleanup);
                else try{using var c=settings.Connect();if(c.Exists(remoteArchive))c.DeleteFile(remoteArchive);c.DeleteDirectory(remoteWork);}catch{state.Report(I18n.T("暫存檔可能仍存在：")+remoteWork, TransferEventKind.Cleanup);}
            }
        }
    }
    internal static void ExtractDownload(string archive,string stage,string destination,IReadOnlyList<FolderTransfer.Item> plan,string digest,CancellationToken ct,TransferState? state=null)
    {
        state??=new TransferState(1);
        using var input=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length>MaxArchiveBytes||!Convert.ToHexString(SHA256.HashData(input)).Equals(digest,StringComparison.OrdinalIgnoreCase))throw new IOException("Packed archive digest mismatch");
        input.Position=0;
        var expected=plan.Skip(1).ToDictionary(x=>Path.GetRelativePath(destination,x.Local).Replace('\\','/'),StringComparer.Ordinal);
        var actual=new Dictionary<string,ManifestItem>(StringComparer.Ordinal);long total=0;
        var createdFiles=new List<string>();var createdDirs=new List<string>();
        FolderTransfer.MakeLocalDirectory(stage);createdDirs.Add(stage);
        bool committed=false;
        try{
        using var tar=new TarReader(input,leaveOpen:true);TarEntry? entry;List<ManifestItem>? manifest=null;
        while((entry=tar.GetNextEntry())!=null){
            ct.ThrowIfCancellationRequested();
            if(entry.Name=="manifest.json"){
                if(manifest!=null||entry.EntryType!=TarEntryType.RegularFile||entry.Length>16*1024*1024||entry.DataStream==null)throw new IOException("Invalid packed manifest");
                manifest=JsonSerializer.Deserialize<List<ManifestItem>>(entry.DataStream)??throw new IOException("Missing manifest");continue;
            }
            if(!entry.Name.StartsWith("data/",StringComparison.Ordinal))throw new IOException("Unexpected packed entry");
            string name=entry.Name[5..].TrimEnd('/');
            if(!expected.TryGetValue(name,out var item)||actual.ContainsKey(name))throw new IOException("Unexpected packed path");
            string target=Path.Combine(stage,name.Replace('/',Path.DirectorySeparatorChar));
            FolderTransfer.CheckLocal(Path.GetDirectoryName(target)!,true);
            TransferBudget.CheckFloor(target);
            if(item.Directory){if(entry.EntryType!=TarEntryType.Directory)throw new IOException("Invalid packed directory");FolderTransfer.MakeLocalDirectory(target);createdDirs.Add(target);actual.Add(name,new(name,-1,null));continue;}
            if(entry.EntryType!=TarEntryType.RegularFile||entry.Length<0||entry.Length>1048576||entry.Length!=item.Size||entry.DataStream==null||(total+=entry.Length)>MaxBytes)throw new IOException("Invalid packed file");
            using(var output=new TransferBudget.Output(target,entry.Length)){
                createdFiles.Add(target);FileOperationSecurity.CopyExact(entry.DataStream,output,entry.Length,ct);output.Complete();
                using var check=output.DetachCompleted();using var zone=SecurityHardening.MarkPinnedDownload(target,check);
                check.Position=0;actual.Add(name,new(name,entry.Length,Convert.ToHexString(SHA256.HashData(check)).ToLowerInvariant()));
            }
        }
        if(manifest==null||actual.Count!=expected.Count||manifest.Count!=actual.Count)throw new IOException("Incomplete packed tree");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in manifest)if(!seen.Add(item.Name)||!actual.TryGetValue(item.Name,out var value)||value!=item)throw new IOException("Packed file digest mismatch");
        ct.ThrowIfCancellationRequested();FolderTransfer.CheckLocal(Path.GetDirectoryName(destination)!,true);Directory.Move(stage,destination);committed=true;
        }finally{
            if(!committed){
                foreach(var file in createdFiles.AsEnumerable().Reverse())try{if(File.Exists(file))SafeMove.DeleteLocalObject(file,false);}catch{state.Report("Packed staging file retained: "+file);}
                foreach(var dir in createdDirs.AsEnumerable().Reverse())try{if(Directory.Exists(dir))SafeMove.DeleteLocalObject(dir,true);}catch{state.Report("Packed staging directory retained: "+dir);}
            }
        }
    }
    internal const string DownloadHelper="""
import os,sys,base64,hashlib,tarfile,json,stat,io
os.umask(0o077)
root,work=[os.fsdecode(base64.b64decode(x)) for x in sys.argv[1:]]
assert os.path.dirname(root)==os.path.dirname(work) and os.path.basename(work).startswith('.ms-sftp-pack-')
assert stat.S_ISDIR(os.lstat(work).st_mode) and os.lstat(work).st_mode & 0o077 == 0
assert stat.S_ISDIR(os.lstat(root).st_mode)
archive=os.path.join(work,'payload.tar'); manifest=[]; total=0
with os.fdopen(os.open(archive,os.O_WRONLY|os.O_CREAT|os.O_EXCL|os.O_NOFOLLOW,0o600),'wb') as out,tarfile.open(fileobj=out,mode='w',format=tarfile.PAX_FORMAT) as t:
    def visit(fd,prefix,depth):
        global total
        assert depth<=64
        for name in sorted(os.listdir(fd)):
            assert len(manifest)<10000 and name not in ('.','..') and '\\' not in name
            rel=prefix+name; st=os.stat(name,dir_fd=fd,follow_symlinks=False)
            m=tarfile.TarInfo('data/'+rel)
            if stat.S_ISDIR(st.st_mode):
                m.type=tarfile.DIRTYPE;t.addfile(m);manifest.append(dict(Name=rel,Size=-1,Hash=None))
                child=os.open(name,os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW,dir_fd=fd)
                try: visit(child,rel+'/',depth+1)
                finally: os.close(child)
            else:
                assert stat.S_ISREG(st.st_mode) and st.st_nlink==1 and st.st_size<=1048576
                f=os.open(name,os.O_RDONLY|os.O_NOFOLLOW|os.O_NONBLOCK,dir_fd=fd)
                with os.fdopen(f,'rb') as src:
                    a=os.fstat(src.fileno());assert stat.S_ISREG(a.st_mode) and a.st_nlink==1 and a.st_size<=1048576
                    data=src.read(1048577);b=os.fstat(src.fileno())
                    assert len(data)==a.st_size and a.st_mtime_ns==b.st_mtime_ns and a.st_ctime_ns==b.st_ctime_ns
                total+=len(data);assert total<=536870912
                m.size=len(data);t.addfile(m,io.BytesIO(data));manifest.append(dict(Name=rel,Size=len(data),Hash=hashlib.sha256(data).hexdigest()))
    fd=os.open(root,os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW)
    try: visit(fd,'',1)
    finally: os.close(fd)
    data=json.dumps(manifest).encode();assert len(data)<=16777216
    m=tarfile.TarInfo('manifest.json');m.size=len(data);t.addfile(m,io.BytesIO(data))
h=hashlib.sha256()
with open(archive,'rb') as f:
    for b in iter(lambda:f.read(262144),b''):h.update(b)
print(h.hexdigest())
""";
    internal const string Helper="""
import os,sys,base64,hashlib,tarfile,json,ctypes,stat
os.umask(0o077)
work,dest,digest=[os.fsdecode(base64.b64decode(x)) for x in sys.argv[1:]]
assert os.path.dirname(work)==os.path.dirname(dest)
assert os.path.basename(work).startswith('.ms-sftp-pack-')
assert not os.path.lexists(dest)
assert stat.S_ISDIR(os.lstat(work).st_mode) and os.lstat(work).st_mode & 0o077 == 0
archive=os.path.join(work,'payload.tar')
assert stat.S_ISREG(os.lstat(archive).st_mode)
def hashfile(f):
    h=hashlib.sha256()
    while True:
        b=f.read(262144)
        if not b: return h.hexdigest()
        h.update(b)
with open(archive,'rb') as f:
    assert hashfile(f)==digest
    f.seek(0)
    with tarfile.open(fileobj=f,mode='r:') as t:
        members={}
        for m in t:
            assert len(members)<10001 and m.name not in members
            assert m.isfile() or m.isdir()
            assert not getattr(m,'sparse',None)
            members[m.name]=m
        m=members.pop('manifest.json')
        assert m.isfile() and m.size<=16*1024*1024
        manifest=json.load(t.extractfile(m))
        expected={}
        total=0
        for e in manifest:
            n=e['Name']; parts=n.split('/')
            assert len(parts)<=64 and all(p not in ('','.','..') and '\\' not in p and '\x00' not in p for p in parts)
            assert n not in expected
            expected[n]=e
            m=members['data/'+n]
            if e['Size']==-1: assert m.isdir() and e['Hash'] is None
            else:
                assert m.isfile() and 0<=e['Size']<=1048576 and m.size==e['Size']
                total+=m.size
                assert total<=536870912
        assert set(members)=={'data/'+n for n in expected}
        stage=os.path.join(work,'tree');os.mkdir(stage,0o700)
        for n,e in sorted(expected.items(),key=lambda x:(x[0].count('/'),x[0])):
            p=os.path.join(stage,*n.split('/'))
            if e['Size']==-1: os.mkdir(p,0o700)
            else:
                with t.extractfile(members['data/'+n]) as src,open(p,'xb') as out:
                    while True:
                        b=src.read(262144)
                        if not b: break
                        out.write(b)
                    out.flush();os.fsync(out.fileno())
                with open(p,'rb') as check: assert hashfile(check)==e['Hash']
        libc=ctypes.CDLL(None,use_errno=True)
        rename=libc.renameat2;rename.argtypes=[ctypes.c_int,ctypes.c_char_p,ctypes.c_int,ctypes.c_char_p,ctypes.c_uint];rename.restype=ctypes.c_int
        if rename(-100,os.fsencode(stage),-100,os.fsencode(dest),1)!=0: raise OSError(ctypes.get_errno(),'renameat2')
print('MSPACK1 OK')
""";
}
