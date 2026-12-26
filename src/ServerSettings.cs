using System.Security.Cryptography;
using Renci.SshNet;

namespace MsSftp;

internal sealed class HostKeyException(string observed, string expected, Exception inner) : IOException(I18n.F("SSH Host Key 未驗證或已變更。預期：{0}；實際：{1}", expected, observed), inner)
{
    public string Observed { get; } = observed;
    public string Expected { get; } = expected;
}

internal sealed record ServerSettings(string Host, int Port, string User, string Password, string Fingerprint, ProxySettings? Proxy=null, string SecondaryHost="", int SecondaryPort=22,string KeyPath="",string SecondaryFingerprint="")
{
    internal bool Multi => SecondaryHost.Length>0;
    internal ServerSettings Endpoint(int route) => Multi && route==1 ? this with { Host=SecondaryHost, Port=SecondaryPort, Fingerprint=SecondaryFingerprint, SecondaryHost="", SecondaryFingerprint="" } : this with { SecondaryHost="", SecondaryFingerprint="" };
    internal PrivateKeyFile? OpenKey()
    {
        if(KeyPath.Length==0)return null;
        if(!Path.IsPathFullyQualified(KeyPath)||KeyPath.Length<3||!char.IsAsciiLetter(KeyPath[0])||KeyPath[1]!=':'||KeyPath[2]!=Path.DirectorySeparatorChar)
            throw new IOException("SFTP private key must be on a local fixed drive.");
        string path=Path.GetFullPath(KeyPath);
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new IOException("SFTP private key must be on a local fixed drive.");
        FolderTransfer.CheckLocal(path,false);
        using var handle=SafeMove.OpenManagement(path,false,false,readData:true);
        using var file=new FileStream(handle,FileAccess.Read);
        if(file.Length is <=0 or >1048576)throw new IOException("Invalid SFTP private key size.");
        return Password.Length==0?new PrivateKeyFile(file):new PrivateKeyFile(file,Password);
    }
    internal ConnectionInfo SshInfo(PrivateKeyFile? key)
    {
        if(key==null)return Proxy!=null?ProxyConnectionInfo():new PasswordConnectionInfo(Host,Port,User,System.Text.Encoding.UTF8.GetBytes(Password));
        var auth=new PrivateKeyAuthenticationMethod(User,key);
        return Proxy is {} p?new ConnectionInfo(Host,Port,User,p.SshType,p.Host,p.Port,p.User,p.Password,auth)
            :new ConnectionInfo(Host,Port,User,auth);
    }
    internal ConnectionInfo ProxyConnectionInfo()=>Proxy is {} p?new PasswordConnectionInfo(Host,Port,User,System.Text.Encoding.UTF8.GetBytes(Password),p.SshType,p.Host,p.Port,p.User,p.Password):throw new InvalidOperationException();
    public SftpClient Connect()
    {
        using var key=OpenKey();
        var client = new SftpClient(SshInfo(key));
        client.OperationTimeout=TimeSpan.FromSeconds(60);
        client.KeepAliveInterval=TimeSpan.FromSeconds(15);
        client.BufferSize=128*1024;
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(20);
        string? observed = null;
        client.HostKeyReceived += (_, e) =>
        {
            observed = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = string.Equals(observed, Fingerprint, StringComparison.Ordinal);
        };
        try { client.Connect(); return client; }
        catch (Exception ex)
        {
            client.Dispose();
            if (observed != null && observed != Fingerprint)
                throw new HostKeyException(observed, Fingerprint, ex);
            throw;
        }
    }
}
