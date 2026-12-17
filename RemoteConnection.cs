using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using FluentFTP;
using Entry = MsSftp.MainForm.Entry;
namespace MsSftp;

// Alternate protocols intentionally use one logical transfer per file. SFTP retains its independent SSH workers.
internal abstract class RemoteConnection(LoginProfile profile):IDisposable
{
    protected LoginProfile Profile {get;}=profile;
    public string Protocol=>Profile.Protocol;
    public static RemoteConnection Create(LoginProfile p)=>p.Protocol switch {"ftp" or "ftps"=>new FtpRemote(p),"smb"=>new SmbRemote(p),"http" or "https"=>new DavRemote(p),_=>throw new ArgumentException(I18n.T("不支援的協定"))};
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
    protected abstract void Upload(string local,string remote,Action<long> progress,CancellationToken ct);
    protected abstract void Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected);
    protected abstract void Move(string from,string to);
    protected abstract void Delete(string path);
    public virtual void Dispose(){}
    protected static void Copy(Stream source,Stream dest,Action<long> progress,CancellationToken ct)
    {
        byte[] buffer=new byte[256*1024];long done=0;while(true){ct.ThrowIfCancellationRequested();int n=TransferBudget.ReadWithIdleTimeout(source,buffer.AsMemory(),ct);if(n==0)break;TransferBudget.WriteWithIdleTimeout(dest,buffer.AsMemory(0,n),ct);done+=n;progress(done);}dest.Flush();
    }
    static byte[] Hash(string path,CancellationToken ct)
    {
        using var stream=File.OpenRead(path);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[256*1024];int n;while((n=stream.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);}return hash.GetHashAndReset();
    }
    protected virtual void CheckMoveSource(string path)
    {
        string parent=path[..Math.Max(1,path.LastIndexOf('/'))];
        if(!List(parent).Entries.Any(x=>x.Path==path&&x.Regular&&!x.Directory))throw new IOException(I18n.T("遠端來源不是一般檔案，不刪除。"));
    }
    protected virtual void CheckServerDigest(CancellationToken ct)=>throw new IOException(I18n.T(ServerHash.Unsupported));
    protected virtual byte[] ServerDigest(string path,CancellationToken ct)=>throw new IOException(I18n.T(ServerHash.Unsupported));
    public void Transfer(string local,string remote,bool up,bool verify,TransferState state,CancellationToken ct,bool serverHash=false)
    {
        var w=state.Workers[0];string suffix=".ms-sftp-"+Guid.NewGuid().ToString("N")+".part",temp=(up?remote:local)+suffix;
        string? checkFile=null;bool created=false, committed=false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if(verify&&serverHash)CheckServerDigest(ct);
            string parent=remote[..Math.Max(1,remote.LastIndexOf('/'))];
            var item=up?null:List(parent).Entries.FirstOrDefault(x=>x.Path==remote&&x.Regular&&!x.Directory);
            if(!up&&item==null)throw new IOException(I18n.T("遠端來源不存在或不是一般檔案。"));
            long size=up?new FileInfo(local).Length:item!.Size;state.Total=Math.Max(0,size);
            if(!up)TransferBudget.MaxForOutput(temp,size);
            if(up?Exists(remote):File.Exists(local)||Directory.Exists(local))throw new IOException(I18n.T("目的檔案已存在，不會覆寫。"));
            state.Phase=up?"Uploading":"Downloading";w.Status=Protocol.ToUpperInvariant()+" stream";
            void Progress(long bytes){Interlocked.Exchange(ref w.WireBytes,bytes);Interlocked.Exchange(ref w.InFlight,bytes);}
            created=true;
            if(up)Upload(local,temp,Progress,ct);else Download(remote,temp,Progress,ct,size);
            ct.ThrowIfCancellationRequested();
            if(up){var actual=List(parent).Entries.FirstOrDefault(x=>x.Path==temp&&!x.Directory);if(actual==null||(actual.Size>=0&&actual.Size!=size))throw new IOException(I18n.T("遠端暫存檔大小不符或無法確認。"));}
            else {long actual=new FileInfo(temp).Length;if(size>=0&&actual!=size)throw new IOException(I18n.T("本機暫存檔大小不符。"));size=actual;}
            state.Total=size;state.Completed=size;Interlocked.Exchange(ref w.InFlight,0);state.Phase="Validating";
            if(verify&&serverHash){state.Phase="SHA-256 server verification";if(!Hash(up?local:temp,ct).AsSpan().SequenceEqual(ServerDigest(up?temp:remote,ct)))throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));}
            else if(verify){state.Events.Enqueue(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size));state.Phase="SHA-256 verification (full remote read)";checkFile=Path.Combine(!up&&TransferBudget.IsDragCache(local)?Path.GetDirectoryName(local)!:Path.GetTempPath(),"ms-sftp-"+Guid.NewGuid().ToString("N")+".verify");Download(up?temp:remote,checkFile,_=>{},ct,size);if(!Hash(up?local:temp,ct).AsSpan().SequenceEqual(Hash(checkFile,ct)))throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));}
            ct.ThrowIfCancellationRequested();
            if(up){if(Exists(remote))throw new IOException(I18n.T("遠端目的檔案已出現。"));Move(temp,remote);}else {SecurityHardening.MarkDownload(temp,state);File.Move(temp,local,false);}
            committed=true;w.Status="Done";state.Phase="Completed";
        }
        catch{w.Status=ct.IsCancellationRequested?"Cancelled":"Failed";throw;}
        finally{if(checkFile!=null)try{File.Delete(checkFile);}catch{} if(created&&!committed)try{if(up){if(Protocol is "http" or "https")throw new IOException(I18n.T("WebDAV 暫存檔不自動刪除。"));Delete(temp);}else File.Delete(temp);}catch{state.Events.Enqueue(I18n.T("暫存檔可能仍存在：")+temp);}}
    }
}
internal sealed class FtpRemote(LoginProfile p):RemoteConnection(p)
{
    FtpConfig Config()=>new(){EncryptionMode=Protocol=="ftps"?FtpEncryptionMode.Explicit:FtpEncryptionMode.None,DataConnectionEncryption=true,ValidateAnyCertificate=false,ConnectTimeout=20000,ReadTimeout=30000,DataConnectionConnectTimeout=20000,DataConnectionReadTimeout=30000,TimeConversion=FtpDate.UTC,DataConnectionType=TransferBudget.FtpPasvEx?FtpDataConnectionType.PASVEX:FtpDataConnectionType.EPSV};
    FtpClient Connect(){var c=new FtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,Config());try{c.Connect();return c;}catch{c.Dispose();throw;}}
    string PathFor(string path)=>Normalize((string.IsNullOrWhiteSpace(Profile.Root)?"/":Profile.Root)+"/"+Normalize(path).TrimStart('/'));
    public override (string Path,List<Entry> Entries) List(string path){path=Normalize(path);using var c=Connect();if(!c.DirectoryExists(PathFor(path)))throw new IOException(I18n.T("FTP 資料夾不存在。"));var list=c.GetListing(PathFor(path)).Where(x=>x.Name is not ("." or "..")&&!x.Name.Contains('/')&&!x.Name.Contains('\\')).Select(x=>new Entry(x.Name,Join(path,x.Name),x.Type==FtpObjectType.Directory,x.Size,x.Type==FtpObjectType.File,x.Modified==DateTime.MinValue?null:new DateTimeOffset(DateTime.SpecifyKind(x.Modified,DateTimeKind.Utc))));return(path,Sort(path,list));}
    protected override bool Exists(string path){using var c=Connect();return c.FileExists(PathFor(path))||c.DirectoryExists(PathFor(path));}
    protected override void CheckServerDigest(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();using var c=Connect();ct.ThrowIfCancellationRequested();
        if(!c.HashAlgorithms.HasFlag(FtpHashAlgorithm.SHA256)&&!c.HasFeature(FtpCapability.XSHA256))throw new IOException(I18n.T(ServerHash.Unsupported));
    }
    protected override byte[] ServerDigest(string path,CancellationToken ct)=>DigestAsync(path,ct).GetAwaiter().GetResult();
    async Task<byte[]> DigestAsync(string path,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var cfg=Config();cfg.ReadTimeout=(int)Math.Min(int.MaxValue,TransferBudget.JobDeadline.TotalMilliseconds);
        using var c=new AsyncFtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,cfg);
        try{await c.Connect(ct).ConfigureAwait(false);var hash=await c.GetChecksum(PathFor(path),FtpHashAlgorithm.SHA256,ct).ConfigureAwait(false);ct.ThrowIfCancellationRequested();if(!hash.IsValid||hash.Algorithm!=FtpHashAlgorithm.SHA256)throw new IOException(I18n.T(ServerHash.Unsupported));return ServerHash.Parse(hash.Value+"  -");}
        catch(Exception) when(!ct.IsCancellationRequested){throw new IOException(I18n.T(ServerHash.Unsupported));}
    }
    sealed class InlineProgress(Action<long> callback):IProgress<FtpProgress>{public void Report(FtpProgress value)=>callback(value.TransferredBytes);}
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct)=>UploadAsync(local,remote,progress,ct).GetAwaiter().GetResult();
    async Task UploadAsync(string local,string remote,Action<long> progress,CancellationToken ct){using var c=new AsyncFtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,Config());await c.Connect(ct);var result=await c.UploadFile(local,PathFor(remote),FtpRemoteExists.Skip,false,FtpVerify.None,new InlineProgress(progress),ct);if(result!=FtpStatus.Success)throw new IOException(I18n.T("FTP 上傳未成功：")+result);}
    protected override void Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected)=>DownloadAsync(remote,local,progress,ct,expected).GetAwaiter().GetResult();
    async Task DownloadAsync(string remote,string local,Action<long> progress,CancellationToken ct,long expected)
    {
        using var c=new AsyncFtpClient(Profile.Host,Profile.User,Profile.Password,Profile.Port,Config());
        await c.Connect(ct);using var dst=new TransferBudget.Output(local,expected);
        if(!await c.DownloadStream(dst,PathFor(remote),progress:new InlineProgress(progress),token:ct))throw new IOException(I18n.T("FTP 下載未成功。"));
        dst.Complete();
    }
    protected override void Move(string from,string to){using var c=Connect();if(!c.MoveFile(PathFor(from),PathFor(to),FtpRemoteExists.Skip))throw new IOException(I18n.T("FTP 重新命名失敗。"));}
    protected override void Delete(string path){using var c=Connect();if(c.FileExists(PathFor(path)))c.DeleteFile(PathFor(path));}
}
internal sealed class SmbRemote:RemoteConnection
{
    readonly string root;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct NetResource{public int Scope,Type,DisplayType,Usage;public string? LocalName,RemoteName,Comment,Provider;}
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,EntryPoint="WNetAddConnection2W")] static extern int Add(ref NetResource resource,string? password,string? username,int flags);
    public SmbRemote(LoginProfile p):base(p)
    {
        if(p.Port!=445)throw new ArgumentException(I18n.T("Windows SMB 僅使用預設 445 埠。"));
        string host=p.Host.Trim();if(host.Contains(':')||host.Contains('/')||host.Contains('\\')||host.Length==0)throw new ArgumentException(I18n.T("SMB Host 請輸入伺服器名稱或 IPv4（IPv6 可使用 ipv6-literal.net 名稱）。"));
        string share=p.Root.Trim('/','\\');if(share.Length==0||share.Contains('/')||share.Contains('\\')||share is "." or "..")throw new ArgumentException(I18n.T("SMB 需填入單一共享名稱，例如 Backup。"));
        root=$@"\\{host}\{share}";
        if(p.User.Length>0){var r=new NetResource{Type=1,RemoteName=root};int code=Add(ref r,p.Password,p.User,0);if(code!=0)throw new Win32Exception(code);}
        // Windows redirector owns the session. Never forcibly disconnect mappings other apps might be using.
        if(!Directory.Exists(root))throw new IOException(I18n.T("SMB 共享無法存取：")+root);
    }
    string PathFor(string path){var parts=Normalize(path).Split('/',StringSplitOptions.RemoveEmptyEntries);if(parts.Any(x=>x.IndexOfAny(Path.GetInvalidFileNameChars())>=0||x.EndsWith('.')||x.EndsWith(' ')))throw new IOException(I18n.T("不合法的 SMB 路徑。"));return Path.Combine(root,Path.Combine(parts));}
    internal StreamingExport.Reader OpenStreaming(Entry entry)
    {
        string path=PathFor(entry.Path);
        void Validate(){var info=new FileInfo(path);if(!info.Exists||info.Length!=entry.Size||(info.Attributes&FileAttributes.ReparsePoint)!=0||(entry.Modified is {} m&&info.LastWriteTimeUtc!=m.UtcDateTime))throw new IOException(I18n.T("來源檔案在傳輸時變動。"));}
        Validate();var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.RandomAccess);
        try{Validate();return new StreamingExport.Reader(stream,null,Validate);}catch{stream.Dispose();throw;}
    }
    public override (string Path,List<Entry> Entries) List(string path){path=Normalize(path);var dir=new DirectoryInfo(PathFor(path));var rows=dir.EnumerateFileSystemInfos().Select(x=>new Entry(x.Name,Join(path,x.Name),x is DirectoryInfo,x is FileInfo f?f.Length:0,x is FileInfo,x.LastWriteTimeUtc));return(path,Sort(path,rows));}
    protected override bool Exists(string path)=>File.Exists(PathFor(path))||Directory.Exists(PathFor(path));
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct){using var src=File.OpenRead(local);using var dst=new FileStream(PathFor(remote),FileMode.CreateNew,FileAccess.Write,FileShare.None);Copy(src,dst,progress,ct);}
    protected override void Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected){using var src=File.OpenRead(PathFor(remote));using var dst=new TransferBudget.Output(local,expected);Copy(src,dst,progress,ct);dst.Complete();}
    protected override void Move(string from,string to)=>File.Move(PathFor(from),PathFor(to),false);
    protected override void Delete(string path)=>File.Delete(PathFor(path));
    protected override void CheckMoveSource(string path){base.CheckMoveSource(path);if((File.GetAttributes(PathFor(path))&FileAttributes.ReparsePoint)!=0)throw new IOException(I18n.T("SMB 來源為重解析點，不刪除。"));}
}
internal sealed class DavRemote:RemoteConnection
{
    readonly HttpClient http;readonly Uri root;static readonly XNamespace D="DAV:";
    public DavRemote(LoginProfile p):base(p)
    {
        string host=p.Host.Trim().Trim('[',']');if(Uri.CheckHostName(host)==UriHostNameType.Unknown)throw new ArgumentException(I18n.T("WebDAV Host 請輸入主機名稱或 IP，路徑另填。"));
        root=new UriBuilder(p.Protocol,host,p.Port,Escape(Normalize(p.Root))+"/").Uri;
        // Normalize root slash and forbid redirects (no credential forwarding to another host).
        if(root.AbsolutePath=="//")root=new UriBuilder(p.Protocol,host,p.Port,"/").Uri;
        var handler=new HttpClientHandler{AllowAutoRedirect=false,Credentials=p.User.Length==0?null:new NetworkCredential(p.User,p.Password),PreAuthenticate=true};http=new HttpClient(handler){Timeout=System.Threading.Timeout.InfiniteTimeSpan};
    }
    static string Escape(string path)=>string.Join('/',path.Split('/').Select(Uri.EscapeDataString));
    Uri Url(string path)=>new(root,Escape(Normalize(path)).TrimStart('/'));
    Uri Folder(string path)=>new(Url(path).AbsoluteUri.TrimEnd('/')+"/");
    HttpResponseMessage Request(string method,Uri url,HttpContent? content=null,CancellationToken ct=default,Action<HttpRequestMessage>? configure=null)
    {
        using var headers=CancellationTokenSource.CreateLinkedTokenSource(ct);if(content is UploadContent upload){
            upload.BodyStarted=()=>headers.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
            upload.BodySent=()=>headers.CancelAfter(TimeSpan.FromSeconds(60));
        }
        // Bound initial authentication/headers too; a PUT suspends this timer while its body is being sent.
        headers.CancelAfter(TimeSpan.FromSeconds(60));
        using var req=new HttpRequestMessage(new HttpMethod(method),url){Content=content};configure?.Invoke(req);return http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,headers.Token).GetAwaiter().GetResult();
    }
    public override (string Path,List<Entry> Entries) List(string path)
    {
        path=Normalize(path);var folder=Folder(path);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var response=Request("PROPFIND",folder,new StringContent("<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>",System.Text.Encoding.UTF8,"application/xml"),timeout.Token,r=>r.Headers.TryAddWithoutValidation("Depth","1"));response.EnsureSuccessStatusCode();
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
    }
    protected override bool Exists(string path){string parent=path[..Math.Max(1,path.LastIndexOf('/'))];return List(parent).Entries.Any(x=>x.Path==path);}
    sealed class UploadContent(string path,Action<long> progress,CancellationToken token):HttpContent
    {
        internal Action? BodyStarted,BodySent;
        protected override bool TryComputeLength(out long length){length=new FileInfo(path).Length;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,token);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancellationToken){BodyStarted?.Invoke();using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,cancellationToken);using var src=File.OpenRead(path);byte[] b=new byte[256*1024];long done=0;int n;while((n=await src.ReadAsync(b.AsMemory(),linked.Token))>0){using(var idle=CancellationTokenSource.CreateLinkedTokenSource(linked.Token)){idle.CancelAfter(TimeSpan.FromSeconds(60));await stream.WriteAsync(b.AsMemory(0,n),idle.Token);}done+=n;progress(done);}BodySent?.Invoke();}
    }
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct){using var r=Request("PUT",Url(remote),new UploadContent(local,progress,ct),ct,q=>q.Headers.TryAddWithoutValidation("If-None-Match","*"));r.EnsureSuccessStatusCode();}
    protected override void Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected){using var r=Request("GET",Url(remote),null,ct);r.EnsureSuccessStatusCode();if(r.Content.Headers.ContentLength is long length){if(expected>=0&&length!=expected)throw new IOException(I18n.T("本機暫存檔大小不符。"));expected=length;}using var src=r.Content.ReadAsStream(ct);using var dst=new TransferBudget.Output(local,expected);Copy(src,dst,progress,ct);dst.Complete();}
    protected override void Move(string from,string to){using var r=Request("MOVE",Url(from),null,default,q=>{q.Headers.TryAddWithoutValidation("Destination",Url(to).AbsoluteUri);q.Headers.TryAddWithoutValidation("Overwrite","F");});r.EnsureSuccessStatusCode();}
    protected override void Delete(string path){using var r=Request("DELETE",Url(path));if(r.StatusCode!=HttpStatusCode.NotFound)r.EnsureSuccessStatusCode();}
    public override void Dispose()=>http.Dispose();
}
