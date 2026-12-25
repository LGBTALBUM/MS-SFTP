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
    // Allow large/slow backing stores more time without leaving a small hash
    // running until the whole (potentially 48-hour) job deadline.
    internal static TimeSpan Deadline(long size,bool probe) => probe?TimeSpan.FromSeconds(30):
        TimeSpan.FromSeconds(Math.Min(TransferBudget.JobDeadline.TotalSeconds,300+Math.Max(0,size)/2097152d));
    internal static byte[] Sftp(ServerSettings settings,string path,CancellationToken ct,bool probe=false,long size=0)
    {
        ct.ThrowIfCancellationRequested();
        using var key=settings.OpenKey();
        using var client=new SshClient(settings.SshInfo(key));
        client.ConnectionInfo.Timeout=TimeSpan.FromSeconds(20);
        client.KeepAliveInterval=TimeSpan.FromSeconds(15);
        string? observed=null;
        client.HostKeyReceived+=(_,e)=>{observed="SHA256:"+Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');e.CanTrust=observed==settings.Fingerprint;};
        try{client.Connect();}catch(Exception ex){if(observed!=null&&observed!=settings.Fingerprint)throw new HostKeyException(observed,settings.Fingerprint,ex);ct.ThrowIfCancellationRequested();if(ex is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)throw new ServerDigestUnavailable(I18n.T("伺服器端摘要連線逾時。"),ex);if(TransferRecovery.Transient(ex))throw new ServerDigestUnavailable(I18n.T("SSH Exec 連線或通道已中斷。"),ex);throw;}
        string command;
        try { command=Command(path); }
        catch(IOException ex){throw new ServerDigestUnavailable(I18n.T("路徑不支援伺服器端摘要指令。"),ex);}
        using var cmd=client.CreateCommand(command);
        cmd.CommandTimeout=Deadline(size,probe);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(cmd.CommandTimeout);
        Task running;try{running=cmd.ExecuteAsync(stop.Token);}catch(Exception ex) when(!ct.IsCancellationRequested){throw Failure(ex,stop); }
        // Drain both pipes concurrently, with strict bounds; never log arbitrary output.
        async Task<byte[]> ReadBounded(Stream stream)
        {
            using var output=new MemoryStream();byte[] b=new byte[128];
            try{while(true){int n=await stream.ReadAsync(b.AsMemory(),stop.Token).ConfigureAwait(false);if(n==0)break;if(output.Length+n>4096)throw new ServerDigestUnavailable(I18n.T("摘要回應超過安全大小限制。"));output.Write(b,0,n);}return output.ToArray();}
            catch{stop.Cancel();throw;}
        }
        var stdout=Task.Run(()=>ReadBounded(cmd.OutputStream));var stderr=Task.Run(()=>ReadBounded(cmd.ExtendedOutputStream));
        async Task ObserveCommand(){try{await running.ConfigureAwait(false);}catch{stop.Cancel();throw;}}
        try{Task.WhenAll(ObserveCommand(),stdout,stderr).GetAwaiter().GetResult();}
        catch(Exception ex){
            ct.ThrowIfCancellationRequested();
            var bounded=stdout.Exception?.GetBaseException() as ServerDigestUnavailable??stderr.Exception?.GetBaseException() as ServerDigestUnavailable;
            throw bounded??Failure(ex,stop);
        }
        ct.ThrowIfCancellationRequested();
        if(cmd.ExitStatus!=0)throw new ServerDigestUnavailable(I18n.F("SSH Exec 結束碼：{0}",Convert.ToString(cmd.ExitStatus)??"unknown"));
        try{return Parse(new UTF8Encoding(false,true).GetString(stdout.Result),path);}
        catch(Exception ex) when(ex is IOException or DecoderFallbackException){throw new ServerDigestUnavailable(I18n.T("伺服器回傳的 SHA-256 格式不符。"),ex);}
    }
    static ServerDigestUnavailable Failure(Exception ex,CancellationTokenSource stop) =>
        new(I18n.T(ex is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException || ex is OperationCanceledException && stop.IsCancellationRequested
            ?"伺服器端摘要等待逾時或中斷。":TransferRecovery.Transient(ex)?"SSH Exec 連線或通道已中斷。":"SSH Exec 指令無法完成。"),ex);
}
