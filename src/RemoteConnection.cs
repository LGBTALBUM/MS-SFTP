using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using FluentFTP;
using FluentFTP.Proxy.SyncProxy;
using FluentFTP.Proxy.AsyncProxy;
using Entry = MsSftp.MainForm.Entry;
namespace MsSftp;

// Alternate protocols intentionally use one logical transfer per file. SFTP retains its independent SSH workers.
internal abstract class RemoteConnection(LoginProfile profile):IDisposable
{
    protected LoginProfile Profile {get;}=profile;
    public string Protocol=>Profile.Protocol;
    public static RemoteConnection Create(LoginProfile p){if(p.Protocol=="smb"&&p.Proxy!=null)throw new ArgumentException(I18n.T("此協定不支援所選 Proxy。"));return p.Protocol switch {"ftp" or "ftps"=>new FtpRemote(p),"smb"=>new SmbRemote(p),"http" or "https"=>new DavRemote(p),_=>throw new ArgumentException(I18n.T("不支援的協定"))};}
    protected static string Normalize(string path)
    {
        var parts=new List<string>();
        foreach(var x in path.Split('/')) {if(x is "" or ".")continue;if(x==".."){if(parts.Count>0)parts.RemoveAt(parts.Count-1);continue;} if(x.Contains('\\')||x.Any(char.IsControl))throw new IOException(I18n.T("不支援的路徑字元。"));parts.Add(x);}
        return "/"+string.Join('/',parts);
    }
    protected static string Join(string parent,string name)=>Normalize(parent+"/"+name);
    protected static List<Entry> Sort(string path,IEnumerable<Entry> entries)
    {
        var list=TransferBudget.BoundedList(entries).OrderByDescending(x=>x.Directory).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToList();if(path!="/")list.Insert(0,new("..",Join(path,".."),true,0));return list;
    }
    public abstract (string Path,List<Entry> Entries) List(string path);
    protected abstract bool Exists(string path);
    internal abstract void CreateFolder(string path,CancellationToken ct);
    internal virtual List<Entry> FolderEntries(string path,CancellationToken ct){ct.ThrowIfCancellationRequested();var rows=List(path).Entries.Where(x=>x.Name!="..").ToList();ct.ThrowIfCancellationRequested();return rows;}
    internal virtual void CheckFolderPath(string path,bool directory,CancellationToken ct){
        ct.ThrowIfCancellationRequested();if(path=="/"){if(!directory)throw new IOException("Invalid root");FolderEntries(path,ct);return;}
        string parent="/";var parts=path.TrimStart('/').Split('/');
        for(int i=0;i<parts.Length;i++){var matches=FolderEntries(parent,ct).Where(x=>x.Name==parts[i]).ToList();bool dir=i<parts.Length-1||directory;if(matches.Count!=1||matches[0].Directory!=dir||(!dir&&!matches[0].Regular))throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));parent=Join(parent,parts[i]);}
    }

    internal abstract byte[] Preview(string remote,long expected,int limit,CancellationToken ct);
    protected abstract void Upload(string local,string remote,Action<long> progress,CancellationToken ct);
    protected abstract FileStream Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected);
    protected abstract void Move(string from,string to);
    internal virtual bool SupportsReplace=>false;
    protected virtual void Replace(string from,string to)=>throw new IOException(I18n.T("此協定不支援安全覆寫遠端檔案。"));
    protected abstract void Delete(string path);
    public virtual void Dispose(){}
    protected static void Copy(Stream source,Stream dest,Action<long> progress,CancellationToken ct)
    {
        byte[] buffer=new byte[256*1024];long done=0;while(true){ct.ThrowIfCancellationRequested();int n=TransferBudget.ReadWithIdleTimeout(source,buffer.AsMemory(),ct);if(n==0)break;TransferBudget.WriteWithIdleTimeout(dest,buffer.AsMemory(0,n),ct);done+=n;progress(done);}dest.Flush();
    }
    static byte[] Hash(string path,CancellationToken ct,TransferState? state=null)
    {
        using var stream=File.OpenRead(path);return Hash(stream,ct,state);
    }
    static byte[] Hash(Stream stream,CancellationToken ct,TransferState? state=null)
    {
        stream.Position=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[256*1024];int n;while((n=stream.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);if(state!=null)Interlocked.Add(ref state.VerificationDone,n);}return hash.GetHashAndReset();
    }
    protected virtual void CheckMoveSource(string path)
    {
        string parent=path[..Math.Max(1,path.LastIndexOf('/'))];
        if(!List(parent).Entries.Any(x=>x.Path==path&&x.Regular&&!x.Directory))throw new IOException(I18n.T("遠端來源不是一般檔案，不刪除。"));
    }
    protected virtual void CheckServerDigest(CancellationToken ct)=>throw new ServerDigestUnavailable(I18n.T("此協定或伺服器不支援 SHA-256 摘要。"));
    protected virtual byte[] ServerDigest(string path,long size,CancellationToken ct)=>throw new ServerDigestUnavailable(I18n.T("此協定或伺服器不支援 SHA-256 摘要。"));
    public void Transfer(string local,string remote,bool up,bool verify,TransferState state,CancellationToken ct,bool serverHash=false,bool autoHash=false,Func<ServerDigestUnavailable,bool,VerificationDecision>? chooseVerification=null,bool overwrite=false)
    {
        var w=state.Workers[0];string suffix=".ms-sftp-"+Guid.NewGuid().ToString("N")+".part",temp=(up?remote:local)+suffix;
        string? checkFile=null;bool created=false, committed=false;var commit=new CommitBoundary();FileStream? pinned=null;
        try
        {
            ct.ThrowIfCancellationRequested();
            FolderTransfer.CheckLocal(up?local:Path.GetDirectoryName(local)!,!up);
            CheckFolderPath(up?remote[..Math.Max(1,remote.LastIndexOf('/'))]:remote,up,ct);
            if(verify&&serverHash)VerificationPolicy.AttemptServer(ref serverHash,autoHash,()=>{
                CheckServerDigest(ct);return Array.Empty<byte>();
            },state,ct,chooseVerification);
            string parent=remote[..Math.Max(1,remote.LastIndexOf('/'))];
            var item=up?null:List(parent).Entries.FirstOrDefault(x=>x.Path==remote&&x.Regular&&!x.Directory);
            if(!up&&item==null)throw new IOException(I18n.T("遠端來源不存在或不是一般檔案。"));
            long size=up?new FileInfo(local).Length:item!.Size;
            DateTime sourceTime=up?File.GetLastWriteTimeUtc(local):default;
            state.Total=Math.Max(0,size);
            if(!up)TransferBudget.MaxForOutput(temp,size);
            if(up){
                if(overwrite)FolderTransfer.CheckRemoteDestination(this,remote,false,true,ct);
                else if(Exists(remote))throw new IOException(I18n.T("目的檔案已存在，不會覆寫。"));
            }else FolderTransfer.CheckLocalDestination(local,false,overwrite);
            state.SetPhase(up ? TransferPhase.Uploading : TransferPhase.Downloading);w.Status=Protocol.ToUpperInvariant()+" stream";
            long previousBytes=Interlocked.Read(ref w.WireBytes);
            void Progress(long bytes){Interlocked.Exchange(ref w.WireBytes,previousBytes+bytes);Interlocked.Exchange(ref w.InFlight,bytes);}
            created=true;
            if(up)Upload(local,temp,Progress,ct);else pinned=Download(remote,temp,Progress,ct,size);
            ct.ThrowIfCancellationRequested();
            if(up && (new FileInfo(local).Length!=size || File.GetLastWriteTimeUtc(local)!=sourceTime))
                throw new IOException(I18n.T("來源檔案在傳輸時變動。"));
            if(up){var actual=List(parent).Entries.FirstOrDefault(x=>x.Path==temp&&!x.Directory);if(actual==null||(actual.Size>=0&&actual.Size!=size))throw new IOException(I18n.T("遠端暫存檔大小不符或無法確認。"));}
            else {long actual=pinned!.Length;if(size>=0&&actual!=size)throw new IOException(I18n.T("本機暫存檔大小不符。"));size=actual;}
            state.Total=size;state.Completed=size;Interlocked.Exchange(ref w.InFlight,0);state.SetPhase(TransferPhase.Validating);
            if(verify){
                byte[]? remoteDigest=null;
                if(serverHash){
                    state.SetVerificationPhase(TransferPhase.ServerVerification,size);
                    remoteDigest=VerificationPolicy.AttemptServer(ref serverHash,autoHash,()=>ServerDigest(up?temp:remote,size,ct),state,ct,chooseVerification);
                }
                if(remoteDigest==null){
                    state.Report(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size),TransferEventKind.Verification);
                    state.SetVerificationPhase(TransferPhase.ReadbackVerification,size);
                    checkFile=Path.Combine(!up&&TransferBudget.IsDragCache(local)?Path.GetDirectoryName(local)!:Path.GetTempPath(),"ms-sftp-"+Guid.NewGuid().ToString("N")+".verify");
                    long priorVerification=Interlocked.Read(ref state.VerificationBytes);
                    using var readback=Download(up?temp:remote,checkFile,bytes=>{
                        Interlocked.Exchange(ref state.VerificationBytes,priorVerification+bytes);
                        Interlocked.Exchange(ref state.VerificationDone,bytes);
                    },ct,size);
                    remoteDigest=Hash(readback,ct);SafeMove.DeleteSource(readback,ct);
                }
                state.SetVerificationPhase(TransferPhase.LocalVerification,size);
                byte[] localDigest=up?Hash(local,ct,state):Hash(pinned!,ct,state);
                if(!localDigest.AsSpan().SequenceEqual(remoteDigest))throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));
            }
            ct.ThrowIfCancellationRequested();
            if(up){
                bool replaceDestination=false;
                if(overwrite)replaceDestination=FolderTransfer.CheckRemoteDestination(this,remote,false,true,ct);
                else if(Exists(remote))throw new IOException(I18n.T("遠端目的檔案已出現。"));
                CheckFolderPath(temp,false,ct);
                commit.Begin(ct);if(replaceDestination)Replace(temp,remote);else Move(temp,remote);
            }else{
                using var zone=SecurityHardening.MarkPinnedDownload(temp,pinned!);
                bool replaceDestination=FolderTransfer.CheckLocalDestination(local,false,overwrite);
                commit.Begin(ct);SafeMove.RenameManagement(pinned!.SafeFileHandle,Path.GetFullPath(local),replaceDestination);
            }
            commit.Confirm();committed=true;w.Status="Done";state.SetPhase(TransferPhase.Completed);
        }
        catch(Exception ex){state.RecordFailure(ex);w.Status=ct.IsCancellationRequested?"Cancelled":"Failed";throw;}
        finally{
            pinned?.Dispose();
            if(commit.Uncertain)CommitBoundary.ReportUncertain(state,up?remote:local,temp);
            if(checkFile!=null&&File.Exists(checkFile))state.Report(I18n.T("暫存檔可能仍存在：")+checkFile, TransferEventKind.Cleanup);
            // A failed upload may still be running on the server. Retain its
            // temporary file for inspection; never replay PUT or MOVE here.
            if(created&&!committed&&!commit.Started){
                if(up||File.Exists(temp))state.Report(I18n.T("暫存檔可能仍存在：")+temp,TransferEventKind.Cleanup);
            }
        }
    }
}
internal sealed class FtpRemote(LoginProfile p):RemoteConnection(p)
{
    FtpConfig Config()=>new(){EncryptionMode=Protocol=="ftps"?FtpEncryptionMode.Explicit:FtpEncryptionMode.None,DataConnectionEncryption=true,ValidateAnyCertificate=false,ConnectTimeout=20000,ReadTimeout=30000,DataConnectionConnectTimeout=20000,DataConnectionReadTimeout=30000,TimeConversion=FtpDate.UTC,DataConnectionType=TransferBudget.FtpPasvEx?FtpDataConnectionType.PASVEX:FtpDataConnectionType.EPSV};
    FtpProxyProfile ProxyProfile(ProxySettings proxy)=>new(){ProxyHost=proxy.Host,ProxyPort=proxy.Port,ProxyCredentials=proxy.Credentials!,FtpHost=Profile.Host,FtpPort=Profile.Port,FtpCredentials=new NetworkCredential(Profile.User,Profile.Password)};
    FtpClient SyncClient(FtpConfig cfg){if(Profile.Proxy is not {} proxy)return new FtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,cfg);FtpClient c=proxy.Kind=="socks5"?new FtpClientSocks5Proxy(ProxyProfile(proxy)):new FtpClientHttp11Proxy(ProxyProfile(proxy));c.Config=cfg;return c;}
    AsyncFtpClient AsyncClient(FtpConfig cfg){if(Profile.Proxy is not {} proxy)return new AsyncFtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,cfg);AsyncFtpClient c=proxy.Kind=="socks5"?new AsyncFtpClientSocks5Proxy(ProxyProfile(proxy)):new AsyncFtpClientHttp11Proxy(ProxyProfile(proxy));c.Config=cfg;return c;}
    FtpClient Connect(){var c=SyncClient(Config());try{c.Connect();return c;}catch{c.Dispose();throw;}}
    string PathFor(string path)=>Normalize((string.IsNullOrWhiteSpace(Profile.Root)?"/":Profile.Root)+"/"+Normalize(path).TrimStart('/'));
    public override (string Path,List<Entry> Entries) List(string path)=>ListAsync(path,CancellationToken.None).GetAwaiter().GetResult();
    internal override List<Entry> FolderEntries(string path,CancellationToken ct)=>ListAsync(path,ct).GetAwaiter().GetResult().Entries.Where(x=>x.Name!="..").ToList();
    async Task<(string Path,List<Entry> Entries)> ListAsync(string path,CancellationToken ct)
    {
        path=Normalize(path);using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));var token=deadline.Token;
        using var c=AsyncClient(Config());
        try{
            await c.Connect(token).ConfigureAwait(false);
            if(!await c.DirectoryExists(PathFor(path),token).ConfigureAwait(false))throw new IOException(I18n.T("FTP 資料夾不存在。"));
            // FluentFTP can still buffer raw listing data internally. Enforce the
            // application deadline and reject excessive parsed results before filtering.
            var raw=await c.GetListing(PathFor(path),token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(raw.Length>TransferBudget.DirectoryLimit||raw.Any(x=>x.Name.Length>4096||x.FullName.Length>32768))
                throw new IOException(I18n.T("目錄項目數超過安全限制。"));
            var list=raw.Where(x=>x.Name is not ("." or "..")&&!x.Name.Contains('/')&&!x.Name.Contains('\\')).Select(x=>new Entry(x.Name,Join(path,x.Name),x.Type==FtpObjectType.Directory,x.Size,x.Type==FtpObjectType.File,x.Modified==DateTime.MinValue?null:new DateTimeOffset(DateTime.SpecifyKind(x.Modified,DateTimeKind.Utc))));
            return(path,Sort(path,list));
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException(I18n.T("網路讀取閒置逾時。"));}
    }
    internal override void CreateFolder(string path,CancellationToken ct){ct.ThrowIfCancellationRequested();using var c=Connect();if(!c.CreateDirectory(PathFor(path),false))throw new IOException(I18n.T("無法建立目的資料夾。"));}
    protected override bool Exists(string path){using var c=Connect();return c.FileExists(PathFor(path))||c.DirectoryExists(PathFor(path));}
    protected override void CheckServerDigest(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();using var c=Connect();ct.ThrowIfCancellationRequested();
        if(!c.HashAlgorithms.HasFlag(FtpHashAlgorithm.SHA256)&&!c.HasFeature(FtpCapability.XSHA256))throw new ServerDigestUnavailable(I18n.T("此協定或伺服器不支援 SHA-256 摘要。"));
    }
    protected override byte[] ServerDigest(string path,long size,CancellationToken ct)=>DigestAsync(path,size,ct).GetAwaiter().GetResult();
    async Task<byte[]> DigestAsync(string path,long size,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var cfg=Config();cfg.ReadTimeout=(int)Math.Min(int.MaxValue,ServerHash.Deadline(size,false).TotalMilliseconds);
        using var c=AsyncClient(cfg);
        await c.Connect(ct).ConfigureAwait(false);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ServerHash.Deadline(size,false));
        try{
            var hash=await c.GetChecksum(PathFor(path),FtpHashAlgorithm.SHA256,deadline.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(!hash.IsValid||hash.Algorithm!=FtpHashAlgorithm.SHA256)throw new ServerDigestUnavailable(I18n.T("此協定或伺服器不支援 SHA-256 摘要。"));
            try{return ServerHash.Parse(hash.Value+"  -");}
            catch(IOException ex){throw new ServerDigestUnavailable(I18n.T("伺服器回傳的 SHA-256 格式不符。"),ex);}
        }catch(OperationCanceledException ex) when(!ct.IsCancellationRequested){throw new ServerDigestUnavailable(I18n.T("伺服器端摘要等待逾時或中斷。"),ex);}
        catch(TimeoutException ex) when(!ct.IsCancellationRequested){throw new ServerDigestUnavailable(I18n.T("伺服器端摘要等待逾時或中斷。"),ex);}
        catch(FluentFTP.Exceptions.FtpHashUnsupportedException ex) when(!ct.IsCancellationRequested){throw new ServerDigestUnavailable(I18n.T("此協定或伺服器不支援 SHA-256 摘要。"),ex);}
        catch(FluentFTP.Exceptions.FtpCommandException ex) when(!ct.IsCancellationRequested&&ex is not FluentFTP.Exceptions.FtpAuthenticationException&&ex.CompletionCode is ("450" or "451" or "452" or "500" or "501" or "502" or "504" or "550")){
            throw new ServerDigestUnavailable(I18n.F("FTP 摘要指令結束碼：{0}",ex.CompletionCode),ex);
        }
    }
    internal override byte[] Preview(string remote,long expected,int limit,CancellationToken ct)
    {
        QuickLook.CheckLength(expected,limit);
        CheckFolderPath(remote,false,ct);
        return PreviewAsync(remote,expected,limit,ct).GetAwaiter().GetResult();
    }
    async Task<byte[]> PreviewAsync(string remote,long expected,int limit,CancellationToken ct)
    {
        using var c=AsyncClient(Config());await c.Connect(ct).ConfigureAwait(false);
        using var output=new QuickLook.BoundedOutput(limit);
        if(!await c.DownloadStream(output,PathFor(remote),token:ct).ConfigureAwait(false))throw new IOException("FTP preview failed");
        ct.ThrowIfCancellationRequested();TransferBudget.ValidateLength(expected,output.Length);
        return output.Bytes();
    }
    sealed class InlineProgress(Action<long> callback):IProgress<FtpProgress>{public void Report(FtpProgress value)=>callback(value.TransferredBytes);}
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct)=>UploadAsync(local,remote,progress,ct).GetAwaiter().GetResult();
    async Task UploadAsync(string local,string remote,Action<long> progress,CancellationToken ct){using var c=AsyncClient(Config());await c.Connect(ct);var result=await c.UploadFile(local,PathFor(remote),FtpRemoteExists.Skip,false,FtpVerify.None,new InlineProgress(progress),ct);if(result!=FtpStatus.Success)throw new IOException(I18n.T("FTP 上傳未成功：")+result);}
    protected override FileStream Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected)=>DownloadAsync(remote,local,progress,ct,expected).GetAwaiter().GetResult();
    async Task<FileStream> DownloadAsync(string remote,string local,Action<long> progress,CancellationToken ct,long expected)
    {
        using var c=AsyncClient(Config());
        await c.Connect(ct);using var dst=new TransferBudget.Output(local,expected);
        if(!await c.DownloadStream(dst,PathFor(remote),progress:new InlineProgress(progress),token:ct))throw new IOException(I18n.T("FTP 下載未成功。"));
        dst.Complete();return dst.DetachCompleted();
    }
    protected override void Move(string from,string to){using var c=Connect();if(!c.MoveFile(PathFor(from),PathFor(to),FtpRemoteExists.Skip))throw new IOException(I18n.T("FTP 重新命名失敗。"));}
    protected override void Delete(string path){using var c=Connect();if(c.FileExists(PathFor(path)))c.DeleteFile(PathFor(path));}
}
internal sealed class SmbRemote:RemoteConnection
{
    readonly string root;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct NetResource{public int Scope,Type,DisplayType,Usage;public string? LocalName,RemoteName,Comment,Provider;}
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,EntryPoint="WNetAddConnection2W")] static extern int Add(ref NetResource resource,string? password,string? username,int flags);
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,EntryPoint="WNetGetUserW")] static extern int GetUser(string name,System.Text.StringBuilder user,ref int size);
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,EntryPoint="WNetCancelConnection2W")] static extern int Cancel(string name,int flags,bool force);
    bool ownsConnection;
    public SmbRemote(LoginProfile p):base(p)
    {
        if(p.Port!=445)throw new ArgumentException(I18n.T("Windows SMB 僅使用預設 445 埠。"));
        string host=p.Host.Trim();
        if(host.Length==0||host is "." or ".."||host.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||"@?:/\\%".Contains(c))||
            Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new ArgumentException(I18n.T("SMB Host 請輸入伺服器名稱或 IPv4（IPv6 可使用 ipv6-literal.net 名稱）。"));
        string share=p.Root.Trim('/','\\');
        if(!MainForm.SafeWindowsName(share)||SecurityHardening.Suspicious(share))
            throw new ArgumentException(I18n.T("SMB 需填入單一共享名稱，例如 Backup。"));
        root=$@"\\{host}\{share}";
        if(p.User.Length>0){
            int length=512;var existing=new System.Text.StringBuilder(length);
            bool absent=GetUser(root,existing,ref length)==2250; // ERROR_NOT_CONNECTED
            var r=new NetResource{Type=1,RemoteName=root};int code=Add(ref r,p.Password,p.User,4); // CONNECT_TEMPORARY
            if(code!=0)throw new Win32Exception(code);
            ownsConnection=absent;
        }
        // Windows redirector owns the session. Never forcibly disconnect mappings other apps might be using.
        if(!Directory.Exists(root)){Dispose();throw new IOException(I18n.T("SMB 共享無法存取：")+root);}
    }
    public override void Dispose(){if(ownsConnection){ownsConnection=false;_ = Cancel(root,0,false);}}
    string PathFor(string path){var parts=Normalize(path).Split('/',StringSplitOptions.RemoveEmptyEntries);if(parts.Any(x=>x.IndexOfAny(Path.GetInvalidFileNameChars())>=0||x.EndsWith('.')||x.EndsWith(' ')))throw new IOException(I18n.T("不合法的 SMB 路徑。"));return Path.Combine(root,Path.Combine(parts));}
    public override (string Path,List<Entry> Entries) List(string path){path=Normalize(path);var dir=new DirectoryInfo(PathFor(path));var rows=dir.EnumerateFileSystemInfos().Select(x=>new Entry(x.Name,Join(path,x.Name),x is DirectoryInfo,x is FileInfo f?f.Length:0,x is FileInfo,x.LastWriteTimeUtc));return(path,Sort(path,rows));}
    internal override void CheckFolderPath(string path,bool directory,CancellationToken ct){ct.ThrowIfCancellationRequested();_ = PathFor(path);string current=root;void Check(string p,bool dir){var a=File.GetAttributes(p);if((a&FileAttributes.ReparsePoint)!=0||((a&FileAttributes.Directory)!=0)!=dir)throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));}Check(current,true);var parts=Normalize(path).Split('/',StringSplitOptions.RemoveEmptyEntries);for(int i=0;i<parts.Length;i++){current=Path.Combine(current,parts[i]);Check(current,i<parts.Length-1||directory);}}
    internal override List<Entry> FolderEntries(string path,CancellationToken ct){CheckFolderPath(path,true,ct);return TransferBudget.BoundedList(new DirectoryInfo(PathFor(path)).EnumerateFileSystemInfos().Select(x=>{ct.ThrowIfCancellationRequested();if((x.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));return new Entry(x.Name,Join(path,x.Name),x is DirectoryInfo,x is FileInfo f?f.Length:0,x is FileInfo); })).ToList();}
    internal override void CreateFolder(string path,CancellationToken ct){ct.ThrowIfCancellationRequested();FolderTransfer.MakeLocalDirectory(PathFor(path));}
    protected override bool Exists(string path)=>File.Exists(PathFor(path))||Directory.Exists(PathFor(path));
    internal override byte[] Preview(string remote,long expected,int limit,CancellationToken ct)
    {
        QuickLook.CheckLength(expected,limit);CheckFolderPath(remote,false,ct);
        using var source=new FileStream(PathFor(remote),FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        TransferBudget.ValidateLength(expected,source.Length);
        return QuickLook.Read(source,source.Length,limit,ct);
    }
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct){using var src=File.OpenRead(local);using var dst=new FileStream(PathFor(remote),FileMode.CreateNew,FileAccess.Write,FileShare.None);Copy(src,dst,progress,ct);}
    protected override FileStream Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected){CheckFolderPath(remote,false,ct);using var src=new FileStream(PathFor(remote),FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);using var dst=new TransferBudget.Output(local,expected);Copy(src,dst,progress,ct);dst.Complete();return dst.DetachCompleted();}
    protected override void Move(string from,string to)=>File.Move(PathFor(from),PathFor(to),false);
    internal override bool SupportsReplace=>true;
    protected override void Replace(string from,string to)=>File.Move(PathFor(from),PathFor(to),true);
    protected override void Delete(string path)=>File.Delete(PathFor(path));
    protected override void CheckMoveSource(string path){base.CheckMoveSource(path);if((File.GetAttributes(PathFor(path))&FileAttributes.ReparsePoint)!=0)throw new IOException(I18n.T("SMB 來源為重解析點，不刪除。"));}
}
internal sealed class DavRemote:RemoteConnection
{
    readonly HttpClient http;readonly Uri root;static readonly XNamespace D="DAV:";
    readonly WebDavUploadPacer pacer=new(TransferBudget.WebDavUploadLimitMiBps);
    HttpClient CreateClient()
    {
        var p=Profile;
        var handler=new HttpClientHandler{AllowAutoRedirect=false,Credentials=p.User.Length==0?null:new NetworkCredential(p.User,p.Password),PreAuthenticate=true,UseProxy=p.Proxy!=null,Proxy=p.Proxy?.Web()};
        return new HttpClient(handler){Timeout=System.Threading.Timeout.InfiniteTimeSpan};
    }
    public DavRemote(LoginProfile p):base(p)
    {
        string host=p.Host.Trim().Trim('[',']');if(Uri.CheckHostName(host)==UriHostNameType.Unknown)throw new ArgumentException(I18n.T("WebDAV Host 請輸入主機名稱或 IP，路徑另填。"));
        root=new UriBuilder(p.Protocol,host,p.Port,Escape(Normalize(p.Root))+"/").Uri;
        // Normalize root slash and forbid redirects (no credential forwarding to another host).
        if(root.AbsolutePath=="//")root=new UriBuilder(p.Protocol,host,p.Port,"/").Uri;
        http=CreateClient();
    }
    static string Escape(string path)=>string.Join('/',path.Split('/').Select(Uri.EscapeDataString));
    Uri Url(string path)=>new(root,Escape(Normalize(path)).TrimStart('/'));
    Uri Folder(string path)=>new(Url(path).AbsoluteUri.TrimEnd('/')+"/");
    // Keep connection establishment, request body and response timeouts separate.
    // Never retry a PUT or MOVE automatically when the server may have committed it.
    sealed class RequestTrace
    {
        internal volatile string Stage="connect / response headers";
        internal long Bytes;
        internal long Length;
    }
    internal static string Describe(Exception ex)
    {
        var parts=new List<string>();
        for(Exception? e=ex;e!=null&&parts.Count<6;e=e.InnerException){
            // Exception messages may contain a URL or credentials. Retain type and
            // native error codes, which identify TLS and socket failures safely.
            string detail=e is System.Net.Sockets.SocketException socket
                ? $"{socket.SocketErrorCode}/{socket.NativeErrorCode}"
                : e is HttpRequestException request?$"{request.HttpRequestError}"
                : e is System.ComponentModel.Win32Exception native?$"0x{native.NativeErrorCode:X8}":"";

            parts.Add(e.GetType().Name+(detail.Length>0?" "+detail:""));
        }
        return string.Join(" → ",parts);
    }
    HttpResponseMessage Request(string method,Uri url,HttpContent? content=null,CancellationToken ct=default,Action<HttpRequestMessage>? configure=null,HttpClient? transport=null)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        using var headers=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var trace=new RequestTrace();
        if(content is UploadContent upload){
            upload.Trace=trace;trace.Length=upload.Length;
            upload.BodyStarted=()=>{trace.Stage="upload body";headers.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);};
            upload.BodySent=()=>{trace.Stage="response after upload";headers.CancelAfter(TimeSpan.FromSeconds(120));};
        }
        headers.CancelAfter(TimeSpan.FromSeconds(60));
        using var req=new HttpRequestMessage(new HttpMethod(method),url){
            Content=content,Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};
        req.Headers.ExpectContinue=false;
        configure?.Invoke(req);
        try{return (transport??http).SendAsync(req,HttpCompletionOption.ResponseHeadersRead,headers.Token).GetAwaiter().GetResult();}
        catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException){
            double elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
            throw new IOException($"WebDAV {method} · {trace.Stage} · {Interlocked.Read(ref trace.Bytes)}/{trace.Length} B · {elapsed:F1}s · {Describe(ex)}",ex);
        }
    }
    public override (string Path,List<Entry> Entries) List(string path)
    {
        path=Normalize(path);var folder=Folder(path);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        const string query="<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>";
        static bool Transient(Exception ex)
        {
            for(Exception? e=ex;e!=null;e=e.InnerException)
                if(e is System.Security.Authentication.AuthenticationException || e is HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError})return false;
            return ex is IOException && ex.InnerException is HttpRequestException;
        }
        HttpClient? recovery=null;
        try {
        HttpResponseMessage ReadListing()
        {
            for(int attempt=0;;attempt++){
                timeout.Token.ThrowIfCancellationRequested();
                try{return Request("PROPFIND",folder,new StringContent(query,System.Text.Encoding.UTF8,"application/xml"),timeout.Token,r=>r.Headers.TryAddWithoutValidation("Depth","1"),recovery);}
                catch(IOException ex) when(attempt==0&&!timeout.IsCancellationRequested&&Transient(ex)){
                    if(timeout.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(400)))timeout.Token.ThrowIfCancellationRequested();
                    // Retry the read-only listing on a new connection pool.
                    recovery=CreateClient();
                }
            }
        }
        using var response=ReadListing();response.EnsureSuccessStatusCode();
        using var body=response.Content.ReadAsStream(timeout.Token);using var bounded=new MemoryStream();byte[] block=new byte[65536];
        while(true){int n=body.ReadAsync(block.AsMemory(),timeout.Token).AsTask().GetAwaiter().GetResult();if(n==0)break;if(bounded.Length+n>16*1024*1024)throw new IOException(I18n.T("WebDAV 目錄回應超過安全限制。"));bounded.Write(block,0,n);}
        timeout.Token.ThrowIfCancellationRequested();bounded.Position=0;
        using var reader=XmlReader.Create(bounded,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=16*1024*1024});var xml=XDocument.Load(reader);timeout.Token.ThrowIfCancellationRequested();var rows=new List<Entry>();
        if(xml.Root?.Name!=D+"multistatus")throw new IOException(I18n.T("WebDAV PROPFIND 未回傳 multistatus。"));
        foreach(var item in xml.Root.Elements(D+"response"))
        {
            string? href=(string?)item.Element(D+"href");if(href==null||!Uri.TryCreate(folder,href,out var uri)||uri.Scheme!=folder.Scheme||uri.Authority!=folder.Authority)continue;
            string prefix=folder.AbsolutePath;if(!uri.AbsolutePath.StartsWith(prefix,StringComparison.Ordinal))continue;string rel=uri.AbsolutePath[prefix.Length..].TrimEnd('/');if(rel.Length==0||rel.Contains('/'))continue;
            string name=Uri.UnescapeDataString(rel);if(name is "." or ".."||name.Contains('/')||name.Contains('\\')||name.Any(char.IsControl))continue;
            var props=item.Elements(D+"propstat").Where(x=>((string?)x.Element(D+"status"))?.Contains(" 200 ")==true).Elements(D+"prop").ToArray();
            if(props.Length==0)continue;
            XElement? Prop(string key)=>props.Select(x=>x.Element(D+key)).FirstOrDefault(x=>x!=null);
            bool dir=Prop("resourcetype")?.Element(D+"collection")!=null;
            long size=long.TryParse((string?)Prop("getcontentlength"),out long n)?n:-1;
            DateTimeOffset? modified=DateTimeOffset.TryParse((string?)Prop("getlastmodified"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var date)?date:null;
            if(rows.Count>=TransferBudget.DirectoryLimit)throw new IOException(I18n.T("目錄項目數超過安全限制。"));
            rows.Add(new(name,Join(path,name),dir,dir?0:size,!dir,modified));
        }
        return(path,Sort(path,rows));
        } finally { recovery?.Dispose(); }
    }
    internal override void CreateFolder(string path,CancellationToken ct){using var r=Request("MKCOL",Folder(path),null,ct);if(r.StatusCode!=HttpStatusCode.Created)throw new IOException(I18n.T("無法建立目的資料夾。"));}
    protected override bool Exists(string path){string parent=path[..Math.Max(1,path.LastIndexOf('/'))];return List(parent).Entries.Any(x=>x.Path==path);}
    sealed class UploadContent(string path,Action<long> progress,CancellationToken token,WebDavUploadPacer pacer):HttpContent
    {
        internal Action? BodyStarted,BodySent;
        internal RequestTrace? Trace;
        readonly long length=new FileInfo(path).Length;
        internal long Length=>length;
        protected override bool TryComputeLength(out long result){result=length;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,token);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancellationToken)
        {
            BodyStarted?.Invoke();
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,cancellationToken);
            using var src=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(src.Length!=length)throw new IOException("WebDAV source length changed");
            if(Trace!=null){Trace.Length=length;Interlocked.Exchange(ref Trace.Bytes,0);}
            byte[] b=new byte[64*1024];long done=0;
            while(done<length){
                linked.Token.ThrowIfCancellationRequested();
                int n=await src.ReadAsync(b.AsMemory(0,(int)Math.Min(b.Length,length-done)),linked.Token).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException("WebDAV source ended early");
                await pacer.WaitAsync(n,linked.Token).ConfigureAwait(false);
                using(var idle=CancellationTokenSource.CreateLinkedTokenSource(linked.Token)){
                    idle.CancelAfter(TimeSpan.FromSeconds(120));
                    try{await stream.WriteAsync(b.AsMemory(0,n),idle.Token).ConfigureAwait(false);}
                    catch(OperationCanceledException) when(!linked.IsCancellationRequested){throw new IOException("WebDAV upload write idle timeout");}
                }
                done+=n;
                if(Trace!=null)Interlocked.Exchange(ref Trace.Bytes,done);
                progress(done);
            }
            BodySent?.Invoke();
        }
    }
    internal override byte[] Preview(string remote,long expected,int limit,CancellationToken ct)
    {
        QuickLook.CheckLength(expected,limit);CheckFolderPath(remote,false,ct);
        using var r=Request("GET",Url(remote),null,ct);r.EnsureSuccessStatusCode();
        if(r.StatusCode!=HttpStatusCode.OK)throw new IOException("Incomplete preview response");
        if(r.Content.Headers.ContentLength is long length){TransferBudget.ValidateLength(expected,length);expected=length;}
        using var src=r.Content.ReadAsStream(ct);
        return QuickLook.Read(src,expected,limit,ct);
    }
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct){using var r=Request("PUT",Url(remote),new UploadContent(local,progress,ct,pacer),ct,q=>q.Headers.TryAddWithoutValidation("If-None-Match","*"));r.EnsureSuccessStatusCode();}
    protected override FileStream Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected){using var r=Request("GET",Url(remote),null,ct);r.EnsureSuccessStatusCode();if(r.Content.Headers.ContentLength is long length){if(expected>=0&&length!=expected)throw new IOException(I18n.T("本機暫存檔大小不符。"));expected=length;}using var src=r.Content.ReadAsStream(ct);using var dst=new TransferBudget.Output(local,expected);Copy(src,dst,progress,ct);dst.Complete();return dst.DetachCompleted();}
    protected override void Move(string from,string to){using var r=Request("MOVE",Url(from),null,default,q=>{q.Headers.TryAddWithoutValidation("Destination",Url(to).AbsoluteUri);q.Headers.TryAddWithoutValidation("Overwrite","F");});r.EnsureSuccessStatusCode();}
    protected override void Delete(string path){using var r=Request("DELETE",Url(path));if(r.StatusCode!=HttpStatusCode.NotFound)r.EnsureSuccessStatusCode();}
    public override void Dispose()=>http.Dispose();
}
