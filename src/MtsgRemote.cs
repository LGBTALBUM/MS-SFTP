using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Quic;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entry = MsSftp.MainForm.Entry;

namespace MsSftp;

// MTSG v1 data API, not SSH/SFTP. A selected QUIC endpoint never falls back to TCP.
internal sealed class MtsgRemote : RemoteConnection
{
    internal const long MaximumFile = 1L << 30;
    const int ListingLimit = 1000, ListingBytes = 2 << 20;
    readonly HttpClient client;
    readonly Uri origin;
    readonly string token;
    internal string Backend {get;}="Native QUIC / HTTP/3";
    static readonly Regex NamePattern = new(@"\A[a-zA-Z0-9][a-zA-Z0-9._ -]{0,119}\z", RegexOptions.CultureInvariant);
    internal static bool ValidName(string name) => NamePattern.IsMatch(name) &&
        !name.EndsWith('.') && !name.EndsWith(' ') && MainForm.SafeWindowsName(name) && !Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:COM|LPT)[0-9]\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string FileRoute(string path)
    {
        if(!path.StartsWith('/') || !ValidName(path[1..]))throw new IOException("MTSG requires a portable, single file name.");
        return "/v1/files/"+Uri.EscapeDataString(path[1..]);
    }
    internal static byte[] Hex32(string value)
    {
        if(value.Length!=64 || !value.All(Uri.IsHexDigit))throw new ArgumentException("MTSG requires a 64-hex certificate fingerprint and data token.");
        return Convert.FromHexString(value);
    }
    internal static bool PinMatches(X509Certificate? cert,byte[] pin,DateTime utc)
    {
        if(cert is null)return false;
        using var copy=X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
        return utc>=copy.NotBefore.ToUniversalTime() && utc<=copy.NotAfter.ToUniversalTime() &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(copy.RawData),pin);
    }
    internal MtsgRemote(LoginProfile p):base(p)
    {
        if(p.Proxy!=null || p.Root.Length!=0 || p.SecondaryHost.Length!=0 || p.KeyPath.Length!=0)
            throw new ArgumentException("MTSG supports a direct HTTPS origin only.");
        var pin=Hex32(p.User); _=Hex32(p.Password);
        var host=p.Host.Trim();
        if(host.Length==0 || host.Length>255 || host.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||"/\\@?#%".Contains(c)) ||
           Uri.CheckHostName(host.Trim('[',']'))==UriHostNameType.Unknown || p.Port is <1 or >65535)
            throw new ArgumentException("Invalid MTSG host or port.");
        origin=new UriBuilder("https",host.Trim('[',']'),p.Port).Uri;
        token=p.Password;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,20348)||!QuicConnection.IsSupported){
            if(!File.Exists(MtsgQuicBridge.Executable))throw new PlatformNotSupportedException("MTSG QUIC helper is missing. Build or install MS-SFTP-MTSG-QUIC.exe next to MS-SFTP.exe. Other protocols remain available.");
            Backend="Go QUIC / HTTP/3";
            client=new HttpClient(new MtsgQuicBridge(pin)){Timeout=Timeout.InfiniteTimeSpan};
            return;
        }
        var handler=new SocketsHttpHandler {
            AllowAutoRedirect=false, UseProxy=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None, ConnectTimeout=TimeSpan.FromSeconds(10),
            MaxResponseHeadersLength=32,
            SslOptions=new SslClientAuthenticationOptions {
                EnabledSslProtocols=SslProtocols.Tls13,
                RemoteCertificateValidationCallback=(_,cert,_,_)=>PinMatches(cert,pin,DateTime.UtcNow)
            }
        };
        client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    HttpResponseMessage Request(HttpMethod method,string route,HttpStatusCode expected,CancellationToken ct,HttpContent? content=null,byte[]? digest=null)
    {
        using var req=new HttpRequestMessage(method,new Uri(origin,route)){
            Version=HttpVersion.Version30,VersionPolicy=HttpVersionPolicy.RequestVersionExact,Content=content
        };
        req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
        if(digest!=null)req.Headers.Add("X-Content-SHA256",Convert.ToHexString(digest).ToLowerInvariant());
        var response=client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).GetAwaiter().GetResult();
        if(response.Version.Major!=3 || response.StatusCode!=expected || response.Content.Headers.ContentEncoding.Count!=0){
            int code=(int)response.StatusCode;response.Dispose();throw new IOException("MTSG request refused (HTTP "+code+"); HTTP/3 required.");
        }
        return response;
    }
    static CancellationTokenSource Deadline(CancellationToken ct,int seconds)
    {
        var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(seconds));return deadline;
    }
    static byte[] ReadBounded(HttpResponseMessage response,int limit,CancellationToken ct)
    {
        if(response.Content.Headers.ContentLength>limit)throw new IOException("MTSG response exceeds limit.");
        using var input=response.Content.ReadAsStreamAsync(ct).GetAwaiter().GetResult();
        using var output=new MemoryStream();byte[] buf=new byte[32*1024];
        while(true){int n=TransferBudget.ReadWithIdleTimeout(input,buf,ct);if(n==0)break;if(output.Length>limit-n)throw new IOException("MTSG response exceeds limit.");output.Write(buf,0,n);}
        TransferBudget.ValidateLength(response.Content.Headers.ContentLength??-1,output.Length);
        return output.ToArray();
    }
    internal static List<Entry> ParseListing(byte[] json)
    {
        if(json.Length>ListingBytes)throw new IOException("MTSG listing exceeds limit.");
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>ListingLimit)throw new IOException("Invalid MTSG listing.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase); var rows=new List<Entry>();
        foreach(var el in doc.RootElement.EnumerateArray()){
            string name=el.GetProperty("name").GetString()??"";
            long size=el.GetProperty("size").GetInt64();
            if(!ValidName(name)||size<0||!seen.Add(name))throw new IOException("MTSG listing contains an unsafe or colliding name.");
            DateTimeOffset? modified=DateTimeOffset.TryParse(el.GetProperty("modified").GetString(),CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)?date:null;
            rows.Add(new(name,"/"+name,false,size,true,modified));
        }
        return rows;
    }
    public override (string Path,List<Entry> Entries) List(string path)=>ListCore(path,CancellationToken.None);
    (string Path,List<Entry> Entries) ListCore(string path,CancellationToken ct)
    {
        if(path!="/")throw new IOException("MTSG supports a flat file listing only.");
        using var stop=Deadline(ct,30);
        using var probe=Request(HttpMethod.Get,"/v1/probe",HttpStatusCode.NoContent,stop.Token);
        using var response=Request(HttpMethod.Get,"/v1/files",HttpStatusCode.OK,stop.Token);
        return("/",Sort("/",ParseListing(ReadBounded(response,ListingBytes,stop.Token))));
    }
    internal override List<Entry> FolderEntries(string path,CancellationToken ct)=>ListCore(path,ct).Entries;
    protected override bool Exists(string path)=>List("/").Entries.Any(x=>string.Equals(x.Path,path,StringComparison.OrdinalIgnoreCase));
    internal override void CreateFolder(string path,CancellationToken ct)=>throw new NotSupportedException("MTSG does not support folders.");
    protected override void Move(string from,string to)=>throw new NotSupportedException("MTSG does not support rename.");
    protected override void Delete(string path)=>throw new NotSupportedException("MTSG does not support delete.");
    protected override void Upload(string local,string remote,Action<long> progress,CancellationToken ct)=>throw new NotSupportedException("MTSG uses server-side atomic PUT.");
    protected override FileStream Download(string remote,string local,Action<long> progress,CancellationToken ct,long expected)
    {
        if(expected>MaximumFile)throw new IOException("MTSG file exceeds 1 GiB.");
        using var stop=Deadline(ct,1800);
        using var response=Request(HttpMethod.Get,FileRoute(remote),HttpStatusCode.OK,stop.Token);
        long length=response.Content.Headers.ContentLength??-1;
        if(length<0||length>MaximumFile||(expected>=0&&length!=expected))throw new IOException("MTSG download length is absent, changed or too large.");
        using var output=new TransferBudget.Output(local,length,length);
        using var input=response.Content.ReadAsStreamAsync(stop.Token).GetAwaiter().GetResult();
        Copy(input,output,progress,stop.Token);
        output.Complete();return output.DetachCompleted();
    }
    internal override byte[] Preview(string remote,long expected,int limit,CancellationToken ct)
    {
        QuickLook.CheckLength(expected,limit);
        using var stop=Deadline(ct,30);
        using var response=Request(HttpMethod.Get,FileRoute(remote),HttpStatusCode.OK,stop.Token);
        if(response.Content.Headers.ContentLength!=expected)throw new IOException("MTSG preview length changed.");
        return ReadBounded(response,limit,stop.Token);
    }
    // The MTSG server already stages, checks SHA-256 and atomically creates
    // the final name. The generic alternate-protocol rename flow cannot be used.
    public override void Transfer(string local,string remote,bool up,bool verify,TransferState state,CancellationToken ct,bool serverHash=false,bool autoHash=false,Func<ServerDigestUnavailable,bool,VerificationDecision>? chooseVerification=null,bool overwrite=false)
    {
        _=FileRoute(remote);
        if(overwrite)throw new IOException("MTSG never overwrites files.");
        if(!up){base.Transfer(local,remote,false,verify,state,ct,serverHash,autoHash,chooseVerification);return;}
        var w=state.Workers[0];bool dispatched=false,confirmed=false;
        try{
            using var stop=Deadline(ct,1800);var cancellation=stop.Token;
            using var handle=SafeMove.OpenManagement(local,false,false,readData:true);
            using var input=new FileStream(handle,FileAccess.Read);
            var identity=SafeMove.Identify(handle);long size=identity.Size;
            if(size<0||size>MaximumFile)throw new IOException("MTSG file exceeds 1 GiB.");
            TransferBudget.CheckStreamingSelection([size]);
            state.Total=size;state.SetVerificationPhase(TransferPhase.LocalVerification,size);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[256*1024];int n;
            while((n=TransferBudget.ReadWithIdleTimeout(input,buffer,cancellation))!=0){
                cancellation.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);Interlocked.Add(ref state.VerificationDone,n);
            }
            if(input.Position!=size||SafeMove.Identify(handle)!=identity)throw new IOException("MTSG upload source changed.");
            byte[] digest=hash.GetHashAndReset();input.Position=0;
            state.SetPhase(TransferPhase.Uploading);w.Status="QUIC / HTTP/3";
            using var content=new SinglePutContent(input,size,bytes=>{Interlocked.Exchange(ref w.WireBytes,bytes);Interlocked.Exchange(ref w.InFlight,bytes);},cancellation);
            cancellation.ThrowIfCancellationRequested();dispatched=true;
            using var response=Request(HttpMethod.Put,FileRoute(remote),HttpStatusCode.Created,cancellation,content,digest);
            if(!response.Headers.TryGetValues("X-Content-SHA256",out var values)||values.Count()!=1||
                !CryptographicOperations.FixedTimeEquals(Hex32(values.Single()),digest)||SafeMove.Identify(handle)!=identity)
                throw new IOException("MTSG upload SHA-256 confirmation missing or mismatched.");
            confirmed=true;state.Completed=size;Interlocked.Exchange(ref w.InFlight,0);w.Status="Done";state.SetPhase(TransferPhase.Completed);
        }catch(Exception ex){
            state.RecordFailure(ex);w.Status=ct.IsCancellationRequested?"Cancelled":"Failed";
            if(dispatched&&!confirmed){state.SetPhase(TransferPhase.Incomplete);state.Report("MTSG PUT result unconfirmed; inspect remote destination before retrying. Source retained.",TransferEventKind.Cleanup);}
            throw;
        }
    }
    sealed class SinglePutContent(Stream source,long length,Action<long> progress,CancellationToken cancellation):HttpContent
    {
        int started;
        protected override bool TryComputeLength(out long size){size=length;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,cancellation);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken ct)
        {
            if(Interlocked.Exchange(ref started,1)!=0)throw new IOException("MTSG PUT replay refused.");
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,cancellation);byte[] buf=new byte[256*1024];long total=0;
            while(total<length){
                using var idle=Deadline(linked.Token,60);
                int n=await source.ReadAsync(buf.AsMemory(0,(int)Math.Min(buf.Length,length-total)),idle.Token).ConfigureAwait(false);
                if(n==0)throw new IOException("MTSG upload source shortened.");
                await stream.WriteAsync(buf.AsMemory(0,n),idle.Token).ConfigureAwait(false);total+=n;progress(total);
            }
        }
    }
    public override void Dispose()=>client.Dispose();
}
