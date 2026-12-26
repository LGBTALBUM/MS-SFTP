using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MsSftp;

// A direct GET job; no WebView navigation, cookies, DAV or saved server credentials.
internal sealed class HttpDirectDownload : IDisposable
{
    const int ProbeBytes=4096;
    readonly HttpClient client;
    readonly Uri original;
    readonly bool usesProxy;
    readonly ConcurrentDictionary<string,IPAddress[]> pinnedAddresses=new(StringComparer.OrdinalIgnoreCase);
    Uri final;
    HttpResponseMessage? full;
    Stream? source;
    byte[] prefix=[];
    long discardedProbeBytes;
    EntityTagHeaderValue? tag;
    internal string Name {get;private set;}="download.bin";
    internal long Size {get;private set;}=-1;
    internal bool Ranged=>tag!=null;
    internal sealed class Rejected(string message):IOException(message) { }
    static Rejected Error(string message)=>new(I18n.T(message));
    static Rejected Changed()=>Error("HTTP 檔案或 Range 回應已變更，未提交。");
    static Rejected Page()=>Error("HTTP 回應為網頁，未下載。");
    internal static Uri ParseUrl(string value)
    {
        if(value.Length>8192||value.Any(char.IsControl)||!Uri.TryCreate(value.Trim(),UriKind.Absolute,out var u)||
            u.Scheme is not ("http" or "https")||u.UserInfo.Length!=0||u.Host.Length==0||u.Fragment.Length!=0)
            throw Error("請輸入有效的 HTTP(S) 檔案 URL（不可包含帳密或片段）。");
        return u;
    }
    HttpDirectDownload(Uri url,ProxySettings? proxy)
    {
        original=final=url;
        usesProxy=proxy!=null;
        var handler=new SocketsHttpHandler{
            AllowAutoRedirect=false,UseCookies=false,UseProxy=proxy!=null,Proxy=proxy?.Web(),
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(20),
            MaxConnectionsPerServer=64,MaxResponseHeadersLength=64
        };
        if(!usesProxy)handler.ConnectCallback=ConnectPinned;
        client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    static bool SameAuthority(Uri a,Uri b)=>a.Scheme==b.Scheme&&a.IdnHost.Equals(b.IdnHost,StringComparison.OrdinalIgnoreCase)&&a.Port==b.Port;
    internal static bool PublicAddress(IPAddress ip)
    {
        if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
        byte[] b=ip.GetAddressBytes();
        if(b.Length==4)return b[0]!=0&&b[0]!=10&&b[0]!=127&&b[0]<224&&
            !(b[0]==100&&b[1] is >=64 and <=127)&&!(b[0]==169&&b[1]==254)&&
            !(b[0]==172&&b[1] is >=16 and <=31)&&!(b[0]==192&&b[1]==168)&&
            !(b[0]==192&&b[1]==0)&&!(b[0]==198&&b[1] is 18 or 19)&&
            !(b[0]==198&&b[1]==51&&b[2]==100)&&!(b[0]==203&&b[1]==0&&b[2]==113);
        // Only global unicast; reject special translation/tunnelling and documentation ranges.
        return b.Length==16&&(b[0]&0xe0)==0x20&&
            !(b[0]==0x20&&b[1]==0x02)&&!(b[0]==0x20&&b[1]==0x01&&b[2]<2)&&
            !(b[0]==0x20&&b[1]==0x01&&b[2]==0x0d&&b[3]==0xb8);
    }
    async ValueTask<Stream> ConnectPinned(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        var uri=context.InitialRequestMessage.RequestUri??throw Error("Invalid HTTP destination.");
        string key=uri.GetLeftPart(UriPartial.Authority);
        if(!pinnedAddresses.TryGetValue(key,out var addresses)){
            IPAddress[] resolved=await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host,ct).ConfigureAwait(false);
            var publicAddresses=resolved.Where(PublicAddress).ToArray();
            // Directly entered private hosts remain usable. Redirects to a different origin
            // must be public, and a mixed DNS answer never permits private fallback.
            addresses=SameAuthority(original,uri)&&publicAddresses.Length==0?resolved:publicAddresses;
            if(addresses.Length==0)throw Error("HTTP redirect to a non-public network is blocked.");
            addresses=pinnedAddresses.GetOrAdd(key,addresses);
        }
        Exception? last=null;
        foreach(var address in addresses){
            ct.ThrowIfCancellationRequested();
            var socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
            try{
                await socket.ConnectAsync(new IPEndPoint(address,context.DnsEndPoint.Port),ct).ConfigureAwait(false);
                return new NetworkStream(socket,ownsSocket:true);
            }catch(SocketException ex){last=ex;socket.Dispose();}
            catch{socket.Dispose();throw;}
        }
        throw new IOException("HTTP connection failed.",last);
    }
    internal static HttpDirectDownload Open(string url,ProxySettings? proxy,CancellationToken ct)
    {
        var session=new HttpDirectDownload(ParseUrl(url),proxy);
        try{session.Probe(ct);return session;}catch{session.Dispose();throw;}
    }
    HttpResponseMessage Request(Uri uri,long? from,long? to,EntityTagHeaderValue? validator,CancellationToken ct)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,uri){Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};
        req.Headers.AcceptEncoding.ParseAdd("identity");
        if(from.HasValue)req.Headers.Range=new RangeHeaderValue(from,to);
        if(validator!=null)req.Headers.IfMatch.Add(validator);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        try{return client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,deadline.Token).GetAwaiter().GetResult();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Error("HTTP 回應逾時。");}
    }
    HttpResponseMessage Follow(bool range,CancellationToken ct)
    {
        Uri uri=original;
        for(int i=0;i<=5;i++){
            var response=Request(uri,range?0:null,range?ProbeBytes-1:null,null,ct);
            if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)){final=uri;return response;}
            using(response){
                var next=response.Headers.Location;
                if(next==null||!Uri.TryCreate(uri,next,out var resolved))throw Error("HTTP 重新導向不合法。");
                // Discard fragments, never forward saved origin credentials, prohibit TLS downgrade.
                var dest=ParseUrl(resolved.AbsoluteUri);
                if(usesProxy&&!SameAuthority(original,dest))throw Error("Cross-origin HTTP redirects through a proxy are blocked.");
                if(uri.Scheme=="https"&&dest.Scheme!="https")throw Error("HTTP 重新導向不合法。");
                uri=dest;
            }
        }
        throw Error("HTTP 重新導向不合法。");
    }
    static void CheckHeaders(HttpResponseMessage r)
    {
        string? mime=r.Content.Headers.ContentType?.MediaType;
        if(string.Equals(mime,"text/html",StringComparison.OrdinalIgnoreCase)||string.Equals(mime,"application/xhtml+xml",StringComparison.OrdinalIgnoreCase))throw Page();
        if(r.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
            string.Equals(mime,"multipart/byteranges",StringComparison.OrdinalIgnoreCase))throw Changed();
    }
    internal static bool LooksLikePage(ReadOnlySpan<byte> payload)
    {
        string s;
        if(payload.StartsWith(new byte[]{0xff,0xfe}))s=Encoding.Unicode.GetString(payload);
        else if(payload.StartsWith(new byte[]{0xfe,0xff}))s=Encoding.BigEndianUnicode.GetString(payload);
        else s=Encoding.UTF8.GetString(payload);
        s=s.TrimStart('\uFEFF',' ','\r','\n','\t','\f');
        // Skip leading HTML comments; avoid scanning arbitrary binary/text for tags.
        while(s.StartsWith("<!--",StringComparison.Ordinal)){int end=s.IndexOf("-->",StringComparison.Ordinal);if(end<0)return true;s=s[(end+3)..].TrimStart();}
        return new[]{"<!doctype html","<html","<head","<body","<script","<title","<meta","<iframe","<div","<h1","<form"}.Any(x=>s.StartsWith(x,StringComparison.OrdinalIgnoreCase));
    }
    static byte[] ReadPrefix(Stream stream,long length,CancellationToken ct)
    {
        byte[] bytes=new byte[(int)Math.Min(ProbeBytes,length<0?ProbeBytes:length)];
        int got=0;
        while(got<bytes.Length){int n=TransferBudget.ReadWithIdleTimeout(stream,bytes.AsMemory(got),ct);if(n==0)break;got+=n;}
        if(length>=0&&got!=bytes.Length)throw Changed();
        if(LooksLikePage(bytes.AsSpan(0,got)))throw Page();
        return bytes[..got];
    }
    static string SafeName(HttpResponseMessage r,Uri uri)
    {
        string? name=r.Content.Headers.ContentDisposition?.FileNameStar??r.Content.Headers.ContentDisposition?.FileName;
        if(name!=null)name=name.Trim('"');
        else name=Uri.UnescapeDataString(uri.Segments.LastOrDefault()??"");
        return name.Length<=180&&MainForm.SafeWindowsName(name)&&!SecurityHardening.Suspicious(name)?name:"download.bin";
    }
    static void CheckRange(HttpResponseMessage r,long first,long last,long size,EntityTagHeaderValue? validator)
    {
        CheckHeaders(r);var cr=r.Content.Headers.ContentRange;
        if(r.StatusCode!=HttpStatusCode.PartialContent||cr==null||!string.Equals(cr.Unit,"bytes",StringComparison.OrdinalIgnoreCase)||
            cr.From!=first||cr.To!=last||cr.Length!=size||(r.Content.Headers.ContentLength is long length&&length!=last-first+1)||
            (validator!=null&&(r.Headers.ETag==null||r.Headers.ETag.IsWeak||r.Headers.ETag.Tag!=validator.Tag)))throw Changed();
    }
    void Probe(CancellationToken ct)
    {
        var r=Follow(true,ct);
        try{
            if(r.StatusCode==HttpStatusCode.PartialContent){
                long size=r.Content.Headers.ContentRange?.Length??-1;
                if(size<=0)throw Changed();
                long last=Math.Min(ProbeBytes,size)-1;
                CheckRange(r,0,last,size,null);
                TransferBudget.CheckStreamingSelection([size]);
                using(var stream=r.Content.ReadAsStream(ct)){
                    prefix=ReadPrefix(stream,last+1,ct);
                    if(TransferBudget.ReadWithIdleTimeout(stream,new byte[1],ct)!=0)throw Changed();
                }
                var validator=r.Headers.ETag;
                if(validator!=null&&!validator.IsWeak&&validator.Tag!="*"){
                    Size=size;Name=SafeName(r,final);tag=validator;return;
                }
                discardedProbeBytes=prefix.Length;
                r.Dispose();r=Follow(false,ct);
            }else if(r.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable){
                r.Dispose();r=Follow(false,ct);
            }
            if(r.StatusCode!=HttpStatusCode.OK)throw Error("HTTP 伺服器未回傳可下載的檔案。");
            CheckHeaders(r);
            Size=r.Content.Headers.ContentLength??-1;
            if(Size>=0)TransferBudget.CheckStreamingSelection([Size]);
            Name=SafeName(r,final);
            source=r.Content.ReadAsStream(ct);
            prefix=ReadPrefix(source,Size,ct);
            full=r;r=null!;
        }finally{r?.Dispose();}
    }
    internal byte[] ResumeIdentity(string destination,long chunk)=>SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new {v="http-direct-1",url=original.AbsoluteUri,resource=final.AbsoluteUri,etag=tag?.Tag,size=Size,chunk,local=Path.GetFullPath(destination).ToUpperInvariant()}));
    // Called only by the one job owner (GUI or future CLI).
    internal void Run(string destination,long chunk,bool resumeEnabled,bool verify,byte[]? expected,TransferState state,CancellationToken ct)
    {
        if(chunk<=0||state.Workers.Length is <1 or >64||expected is {Length:not 32})throw new ArgumentException();
        destination=Path.GetFullPath(destination);
        FolderTransfer.CheckLocal(Path.GetDirectoryName(destination)!,true);
        SecurityHardening.CheckDownloadName(Path.GetFileName(destination));
        if(!MainForm.SafeWindowsName(Path.GetFileName(destination))||FolderTransfer.LocalExists(destination))throw Error("目的檔案已存在或檔名不安全。");
        string temp=destination+".ms-sftp-"+Guid.NewGuid().ToString("N")+".part";
        var boundary=new CommitBoundary();FileStream? data=null;DownloadResume? resume=null;TransferBudget.Reservation? reservation=null;
        try{
            state.Total=Math.Max(0,Size);state.SetPhase(TransferPhase.Downloading);
            Interlocked.Add(ref state.Workers[0].WireBytes,prefix.Length+discardedProbeBytes);
            if(tag!=null){
                long count=(Size-1)/chunk+1;
                if(resumeEnabled&&DownloadResume.Supported(count)&&DownloadResume.LocalSupported(destination)){
                    resume=new DownloadResume(destination,ResumeIdentity(destination,chunk),Size,chunk);
                    temp=resume.Temp;data=resume.Data;
                    if(resume.Existing){state.Completed=resume.Completed.Sum(i=>Math.Min(chunk,Size-i*chunk));state.Report(I18n.F("已恢復 {0} 位元組；提交前強制 SHA-256 驗證。",state.Completed));verify=true;}
                }else{
                    reservation=TransferBudget.Reserve(temp,Size);data=SafeMove.OpenResumeFile(temp,true);
                    data.SetLength(Size);TransferBudget.CheckFloor(temp);
                }
                DownloadRanges(data,temp,chunk,count,resume,state,ct);
            }else{
                if(resumeEnabled)state.Report(I18n.T("HTTP 伺服器不支援安全續傳，改為單流下載。"));
                using var output=new TransferBudget.Output(temp,Size);
                var w=state.Workers[0];w.Status="HTTP stream";
                output.Write(prefix);state.Completed=prefix.Length;
                byte[] buffer=new byte[256*1024];
                while(true){
                    ct.ThrowIfCancellationRequested();int n=TransferBudget.ReadWithIdleTimeout(source!,buffer,ct);if(n==0)break;
                    Interlocked.Add(ref w.WireBytes,n);output.Write(buffer,0,n);Interlocked.Add(ref state.Completed,n);
                }
                output.Complete();data=output.DetachCompleted();state.Total=data.Length;w.Status="Done";
                full?.Dispose();full=null;source=null;
            }
            ct.ThrowIfCancellationRequested();
            state.SetPhase(TransferPhase.Validating);data.Flush(true);TransferBudget.CheckFloor(temp);
            if(data.Length!=state.Total||state.Completed!=state.Total)throw Changed();
            data.Position=0;byte[] test=new byte[(int)Math.Min(ProbeBytes,data.Length)];data.ReadExactly(test);
            if(LooksLikePage(test)||(tag!=null&&!test.AsSpan().SequenceEqual(prefix))){resume?.Reset();throw Changed();}
            if(expected!=null||verify){
                state.SetVerificationPhase(TransferPhase.LocalVerification,state.Total);
                byte[] actual=Hash(data,state.Total,ct,state,false);
                if(expected!=null&&!CryptographicOperations.FixedTimeEquals(actual,expected)){resume?.Reset();throw Error("SHA-256 不一致，未提交檔案。");}
                if(verify&&expected==null){
                    state.SetVerificationPhase(TransferPhase.ReadbackVerification,state.Total);
                    using var check=Request(final,null,null,tag,ct);
                    CheckHeaders(check);
                    if(check.StatusCode!=HttpStatusCode.OK||(tag!=null&&(check.Headers.ETag==null||check.Headers.ETag.IsWeak||check.Headers.ETag.Tag!=tag.Tag))||
                        (check.Content.Headers.ContentLength is long n&&n!=state.Total))throw Changed();
                    using var stream=check.Content.ReadAsStream(ct);
                    if(!CryptographicOperations.FixedTimeEquals(actual,Hash(stream,state.Total,ct,state))){resume?.Reset();throw Error("SHA-256 不一致，未提交檔案。");}
                }
            }
            FolderTransfer.CheckLocal(Path.GetDirectoryName(destination)!,true);
            using(var zone=SecurityHardening.MarkPinnedDownload(temp,data)){
                boundary.Begin(ct);SafeMove.RenameManagement(data.SafeFileHandle,destination);boundary.Confirm();
            }
            resume?.Finish();state.SetPhase(TransferPhase.Completed);
        }catch(Exception ex){
            state.RecordFailure(ex);
            if(boundary.Uncertain)CommitBoundary.ReportUncertain(state,destination,temp);
            else if(resume!=null)state.Report(I18n.F("續傳暫存已保留：{0}",temp),TransferEventKind.Cleanup);
            else if(data!=null&&!boundary.Started)try{SafeMove.DeleteSource(data,CancellationToken.None);data=null;}catch{state.Report(I18n.T("暫存檔可能仍存在：")+temp,TransferEventKind.Cleanup);}
            throw;
        }finally{try{if(resume!=null)resume.Dispose();else data?.Dispose();}finally{reservation?.Dispose();}}
    }
    void DownloadRanges(FileStream data,string temp,long chunk,long count,DownloadResume? resume,TransferState state,CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token=stop.Token;var work=new ChunkWork(count,resume?.Completed);var gate=new object();var handle=data.SafeFileHandle;
        var tasks=state.Workers.Take((int)Math.Min(count,state.Workers.Length)).Select(w=>Task.Run(()=>{
            try{
                byte[] buffer=new byte[256*1024];
                while(true){
                    token.ThrowIfCancellationRequested();
                    (long Index,int Attempt) item;
                    lock(gate){if(!work.TryTake(out item))break;}
                    long first=item.Index*chunk,length=Math.Min(chunk,Size-first),last=first+length-1;
                    w.Status="Chunk "+(item.Index+1);
                    TransferBudget.CheckFloor(temp);
                    using var r=Request(final,first,last,tag,token);
                    CheckRange(r,first,last,Size,tag);
                    using var stream=r.Content.ReadAsStream(token);
                    long done=0;
                    while(done<length){
                        int n=TransferBudget.ReadWithIdleTimeout(stream,buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-done)),token);
                        if(n==0)throw Changed();
                        Interlocked.Add(ref w.WireBytes,n);
                        RandomAccess.Write(handle,buffer.AsSpan(0,n),first+done);
                        done+=n;Interlocked.Exchange(ref w.InFlight,done);
                    }
                    if(TransferBudget.ReadWithIdleTimeout(stream,buffer.AsMemory(0,1),token)!=0)throw Changed();
                    lock(gate){resume?.Record(item.Index);work.Complete();Interlocked.Add(ref state.Completed,length);Interlocked.Exchange(ref w.InFlight,0);}
                }
                w.Status="Done";
            }catch{stop.Cancel();throw;}
        })).ToArray();
        try{Task.WhenAll(tasks).GetAwaiter().GetResult();}
        catch{throw tasks.Where(t=>t.IsFaulted).SelectMany(t=>t.Exception!.Flatten().InnerExceptions).FirstOrDefault(e=>e is not OperationCanceledException)??new OperationCanceledException(token);}
        if(!work.Done)throw Changed();
    }
    static byte[] Hash(Stream stream,long size,CancellationToken ct,TransferState? verification=null,bool remote=true)
    {
        if(stream.CanSeek)stream.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[256*1024];long remaining=size;
        while(remaining>0){ct.ThrowIfCancellationRequested();int n=TransferBudget.ReadWithIdleTimeout(stream,buffer.AsMemory(0,(int)Math.Min(remaining,buffer.Length)),ct);if(n==0)throw Changed();hash.AppendData(buffer,0,n);remaining-=n;if(verification!=null){Interlocked.Add(ref verification.VerificationDone,n);if(remote)Interlocked.Add(ref verification.VerificationBytes,n);}}
        if(TransferBudget.ReadWithIdleTimeout(stream,buffer.AsMemory(0,1),ct)!=0)throw Changed();
        return hash.GetHashAndReset();
    }
    public void Dispose(){source?.Dispose();full?.Dispose();client.Dispose();}
}
