using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;

namespace MsSftp;

internal static class ServerHash
{
    internal const string Unsupported = "伺服器端 SHA-256 不可用；未自動回讀。請選擇完整回讀或關閉驗證。";
    // Direct command for SFTPGo and POSIX hosts. Only a conservative character
    // set is emitted literally, safe in double quotes even on other shells.
    internal static bool DirectPath(string path)=>path.All(c=>char.IsLetterOrDigit(c)||c is '/' or ' ' or '.' or '_' or '-' or '(' or ')' or '[' or ']');
    internal static string Command(string absolutePath)
    {
        if(!absolutePath.StartsWith('/')||absolutePath.Any(char.IsControl)||absolutePath.Length>2048)
            throw new IOException(I18n.T(Unsupported));
        if(DirectPath(absolutePath))return "sha256sum \""+absolutePath+"\"";
        // For other characters, POSIX-only: all filename bytes are octal-encoded;
        // none of the untrusted shell metacharacters are emitted literally.
        string encoded=string.Concat(new UTF8Encoding(false,true).GetBytes(absolutePath).Select(b=>"\\0"+Convert.ToString(b,8).PadLeft(3,'0')));
        return "LC_ALL=C sha256sum < \"$(printf '%b' '"+encoded+"')\"";
    }
    internal static byte[] Parse(string text,string? expectedPath=null)
    {
        // GNU stdin format (used for FTP parsing too), or exact direct filename
        // in GNU (two spaces) / SFTPGo (one space) format. No partial matching.
        text=text.TrimEnd('\r','\n');
        if(text.Length<66||!text[..64].All(Uri.IsHexDigit))throw new IOException(I18n.T(Unsupported));
        string suffix=text[64..];
        bool valid=expectedPath==null?suffix=="  -":DirectPath(expectedPath)?suffix=="  "+expectedPath||suffix==" "+expectedPath||suffix==" *"+expectedPath:suffix=="  -";
        if(!valid)throw new IOException(I18n.T(Unsupported));
        return Convert.FromHexString(text[..64]);
    }
    internal static byte[] Sftp(ServerSettings settings,string path,CancellationToken ct,bool probe=false)
    {
        ct.ThrowIfCancellationRequested();
        using var key=settings.OpenKey();
        using var client=new SshClient(settings.SshInfo(key));
        client.ConnectionInfo.Timeout=TimeSpan.FromSeconds(20);
        client.KeepAliveInterval=TimeSpan.FromSeconds(15);
        string? observed=null;
        client.HostKeyReceived+=(_,e)=>{observed="SHA256:"+Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');e.CanTrust=observed==settings.Fingerprint;};
        try{client.Connect();}catch(Exception ex){if(observed!=null&&observed!=settings.Fingerprint)throw new HostKeyException(observed,settings.Fingerprint,ex);throw;}
        using var cmd=client.CreateCommand(Command(path));
        cmd.CommandTimeout=probe?TimeSpan.FromSeconds(30):TransferBudget.JobDeadline;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task running;try{running=cmd.ExecuteAsync(stop.Token);}catch(Exception) when(!ct.IsCancellationRequested){throw new IOException(I18n.T(Unsupported));}
        // Drain both pipes concurrently, with strict bounds; never log arbitrary output.
        async Task<byte[]> ReadBounded(Stream stream)
        {
            using var output=new MemoryStream();byte[] b=new byte[128];
            try{while(true){int n=await stream.ReadAsync(b.AsMemory(),stop.Token).ConfigureAwait(false);if(n==0)break;if(output.Length+n>4096)throw new IOException(I18n.T(Unsupported));output.Write(b,0,n);}return output.ToArray();}
            catch{stop.Cancel();throw;}
        }
        var stdout=Task.Run(()=>ReadBounded(cmd.OutputStream));var stderr=Task.Run(()=>ReadBounded(cmd.ExtendedOutputStream));
        try{Task.WhenAll(running,stdout,stderr).GetAwaiter().GetResult();}catch{ct.ThrowIfCancellationRequested();throw new IOException(I18n.T(Unsupported));}
        ct.ThrowIfCancellationRequested();
        if(cmd.ExitStatus!=0)throw new IOException(I18n.T(Unsupported));
        return Parse(new UTF8Encoding(false,true).GetString(stdout.Result),path);
    }
}
