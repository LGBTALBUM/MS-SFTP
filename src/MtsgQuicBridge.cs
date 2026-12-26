using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace MsSftp;

// User-mode Go QUIC transport for systems where System.Net.Quic is unavailable.
// No secrets in arguments/environment, no localhost service, no shell or elevation.
internal sealed class MtsgQuicBridge(byte[] pin) : HttpMessageHandler
{
    internal const string FileName="MS-SFTP-MTSG-QUIC.exe";
    internal static string Executable=>Path.Combine(AppContext.BaseDirectory,FileName);
    static void Stop(Process p){try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
    static async Task<byte[]> Header(Stream stream,CancellationToken ct)
    {
        using var data=new MemoryStream();byte[] b=new byte[1];
        while(data.Length<8192){
            if(await stream.ReadAsync(b.AsMemory(),ct).ConfigureAwait(false)==0)throw new IOException("MTSG QUIC helper failed (check UDP reachability, certificate fingerprint and helper version).");
            if(b[0]==10)return data.ToArray();data.WriteByte(b[0]);
        }
        throw new IOException("MTSG QUIC helper header exceeds limit.");
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var start=new ProcessStartInfo(Executable){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            WorkingDirectory=AppContext.BaseDirectory
        };
        var p=Process.Start(start)??throw new IOException("MTSG QUIC helper failed to start.");
        Task? upload=null;bool handedOff=false;
        try{
            using var stop=ct.Register(()=>Stop(p));
            var stdin=p.StandardInput.BaseStream;var stdout=p.StandardOutput.BaseStream;
            long length=request.Content?.Headers.ContentLength??0;
            string digest=request.Headers.TryGetValues("X-Content-SHA256",out var values)?values.Single():"";
            var meta=JsonSerializer.SerializeToUtf8Bytes(new {
                URL=request.RequestUri!.AbsoluteUri,Method=request.Method.Method,
                Token=request.Headers.Authorization!.Parameter,Pin=Convert.ToHexString(pin),Digest=digest,Length=length
            });
            if(meta.Length>=8191)throw new IOException("MTSG QUIC request header exceeds limit.");
            await stdin.WriteAsync(meta,ct).ConfigureAwait(false);
            await stdin.WriteAsync(new byte[]{10},ct).ConfigureAwait(false);
            async Task WriteBody(){
                try{if(request.Content!=null)await request.Content.CopyToAsync(stdin,ct).ConfigureAwait(false);}
                catch{Stop(p);throw;}
                finally{stdin.Dispose();}
            }
            // Read concurrently: a server can reject a PUT before receiving its body.
            upload=WriteBody();
            using var json=JsonDocument.Parse(await Header(stdout,ct).ConfigureAwait(false));
            var root=json.RootElement;
            int status=root.GetProperty("Status").GetInt32();
            long responseLength=root.GetProperty("Length").GetInt64();
            if(status is <100 or >599||responseLength is < -1 or > MtsgRemote.MaximumFile)throw new IOException("Invalid MTSG QUIC helper response.");
            if(status>=200&&status<300)await upload.ConfigureAwait(false);
            else {Stop(p);try{await upload.ConfigureAwait(false);}catch{}}
            // Error bodies are never consumed by MtsgRemote.
            var response=new HttpResponseMessage((HttpStatusCode)status){Version=HttpVersion.Version30,Content=new StreamContent(new ChildStream(p,stdout))};
            if(responseLength>=0)response.Content.Headers.ContentLength=responseLength;
            string? hash=root.GetProperty("Digest").GetString();
            if(!string.IsNullOrEmpty(hash)){_=MtsgRemote.Hex32(hash);response.Headers.Add("X-Content-SHA256",hash);}
            handedOff=true;return response;
        }finally{
            if(!handedOff){Stop(p);if(upload!=null)try{await upload.ConfigureAwait(false);}catch{}p.Dispose();}
        }
    }
    sealed class ChildStream(Process process,Stream pipe):Stream
    {
        bool disposed;
        public override bool CanRead=>!disposed;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override int Read(byte[] b,int offset,int count)=>ReadAsync(b.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken ct)=>ReadAsync(b.AsMemory(offset,count),ct).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)
        {
            if(b.IsEmpty)return 0;
            using var stop=ct.Register(()=>Stop(process));
            int n=await pipe.ReadAsync(b,ct).ConfigureAwait(false);
            if(n==0){await process.WaitForExitAsync(ct).ConfigureAwait(false);if(process.ExitCode!=0)throw new IOException("MTSG QUIC helper transfer incomplete.");}
            return n;
        }
        protected override void Dispose(bool disposing){
            if(disposing&&!disposed){disposed=true;Stop(process);pipe.Dispose();process.Dispose();}
            base.Dispose(disposing);
        }
        public override void Flush()=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long length)=>throw new NotSupportedException();
        public override void Write(byte[] b,int offset,int count)=>throw new NotSupportedException();
    }
}
