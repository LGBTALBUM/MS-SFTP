namespace MsSftp;

// Only managed flat export folders may be reclaimed. The run lease protects
// other instances. An exclusive delete-on-close open protects readers even if
// their handles allowed ordinary FILE_SHARE_DELETE.
internal sealed class DragCache : IDisposable
{
    readonly string root;
    readonly object gate=new();
    readonly Dictionary<string,DateTime> released=new(StringComparer.OrdinalIgnoreCase);
    string? run;
    FileStream? lease;
    public DragCache(string root) => this.root=root;
    static bool Plain(FileSystemInfo d) => (d.Attributes&FileAttributes.ReparsePoint)==0;
    public static void CheckAncestors(string path)
    {
        var ancestors=new Stack<DirectoryInfo>();
        for(DirectoryInfo? d=new(SafeMove.RequireLocalDisk(path));d!=null;d=d.Parent)ancestors.Push(d);
        foreach(var d in ancestors)
            if(d.Exists&&!Plain(d))throw new IOException(I18n.T("拖曳暫存目錄包含重解析點，已拒絕寫入。"));
    }
    public void EnsureRoot()
    {
        lock(gate){CheckAncestors(root);Directory.CreateDirectory(root);CheckAncestors(root);}
    }
    public string CreateFolder()
    {
        lock(gate){
            EnsureRoot();
            if(run==null){
                var path=Path.Combine(root,"run-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(path);
                lease=new FileStream(Path.Combine(path,".lease"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                run=path;
            }
            CheckAncestors(run);
            string folder=Path.Combine(run,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);return folder;
        }
    }
    // Call only when no new consumer can obtain the path/stream from this job.
    // CF_HDROP has no completion notification: advertised paths get a TTL grace period.
    public void Release(string folder,bool deferred=false,bool confirmed=false)
    {
        lock(gate){
            if(run==null||!string.Equals(Path.GetDirectoryName(folder),run,StringComparison.OrdinalIgnoreCase)||!Guid.TryParseExact(Path.GetFileName(folder),"N",out _))return;
            var due=deferred?DateTime.UtcNow+TransferBudget.CacheTtl:DateTime.UtcNow;
            // A later selection change must never shorten an advertised file's lease.
            if(confirmed||!released.TryGetValue(folder,out var previous)||due>previous)released[folder]=due;
        }
    }
    bool TryRemoveFolder(string path,DateTime? cutoff=null)
    {
        try{
            var folder=new DirectoryInfo(path);
            if(!folder.Exists)return true;
            CheckAncestors(path);
            if(!Plain(folder)||folder.EnumerateDirectories().Any())return false;
            var files=folder.EnumerateFiles().Take(100001).ToArray();
            if(files.Length>100000||files.Any(f=>!Plain(f)||(cutoff.HasValue&&f.LastWriteTimeUtc>cutoff.Value)))return false;
            foreach(var file in files){
                try{using var handle=SafeMove.OpenCacheDelete(file.FullName,root,false);SafeMove.DeleteManagement(handle);}
                catch(FileNotFoundException){}catch(IOException){}catch(UnauthorizedAccessException){}catch(System.ComponentModel.Win32Exception){}
            }
            if(folder.EnumerateFileSystemInfos().Any())return false;
            using(var handle=SafeMove.OpenCacheDelete(path,root,true))SafeMove.DeleteManagement(handle);
            return true;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}catch(System.ComponentModel.Win32Exception){return false;}
    }
    public int Sweep(TimeSpan ttl)
    {
        lock(gate){
            CheckAncestors(root);
            if(!Directory.Exists(root))return 0;
            int removed=0;var now=DateTime.UtcNow;var cutoff=now-ttl;
            foreach(var pair in released.ToArray()){
                if(pair.Value<=now&&TryRemoveFolder(pair.Key)){released.Remove(pair.Key);removed++;}
            }
            // A crashed/closed instance is eligible only after TTL; old unrecognised folders stay untouched.
            foreach(var d in new DirectoryInfo(root).EnumerateDirectories("run-*").Take(1000)){
                if(!Guid.TryParseExact(d.Name[4..],"N",out _)||!Plain(d)||string.Equals(run,d.FullName,StringComparison.OrdinalIgnoreCase))continue;
                string marker=Path.Combine(d.FullName,".lease");
                try{
                    if(!File.Exists(marker)||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0||File.GetLastWriteTimeUtc(marker)>cutoff)continue;
                    using(var guard=SafeMove.OpenResumeFile(marker,false)){
                        if(DateTime.FromFileTimeUtc(SafeMove.Identify(guard.SafeFileHandle).LastWrite)>cutoff)continue;
                        var folders=d.EnumerateDirectories().Take(4097).ToArray();
                        if(folders.Length>4096||d.EnumerateFiles().Any(f=>f.Name!=".lease")||folders.Any(f=>!Plain(f)||!Guid.TryParseExact(f.Name,"N",out _)))continue;
                        bool all=true;
                        foreach(var folder in folders)if(!TryRemoveFolder(folder.FullName,cutoff))all=false;
                        if(!all)continue;
                        SafeMove.DeleteManagement(guard.SafeFileHandle);
                    }
                    using(var h=SafeMove.OpenCacheDelete(d.FullName,root,true))SafeMove.DeleteManagement(h);removed++;
                }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.ComponentModel.Win32Exception){}
            }
            return removed;
        }
    }
    public void Dispose(){lock(gate){if(lease!=null){try{lease.WriteByte(0);lease.Flush(true);}catch(IOException){}finally{lease.Dispose();lease=null;}}}}
}
