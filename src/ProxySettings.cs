using System.Net;
using System.Text;
using Renci.SshNet;

namespace MsSftp;

// Explicit connection-local proxy. No implicit fallback or process-wide proxy changes.
internal sealed record ProxySettings(string Kind,string Host,int Port,string User,string Password)
{
    internal static ProxySettings? Create(string protocol,string kind,string host,int port,string user,string password)
    {
        if(kind=="direct")return null;
        if(kind is not ("socks5" or "http")||protocol is not ("sftp" or "ftp" or "ftps" or "http" or "https"))throw new ArgumentException(I18n.T("此協定不支援所選 Proxy。"));
        host=host.Trim();if(host.StartsWith('[')&&host.EndsWith(']'))host=host[1..^1];
        if(host.Length>253||Uri.CheckHostName(host)==UriHostNameType.Unknown||host.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||host.Contains('%')||port is <1 or >65535)
            throw new ArgumentException(I18n.T("Proxy Host 或 Port 不合法。"));
        if(user.Any(char.IsControl)||password.Any(char.IsControl)||Encoding.UTF8.GetByteCount(user)>255||Encoding.UTF8.GetByteCount(password)>255||(user.Length==0&&password.Length!=0)||(kind=="http"&&user.Contains(':')))
            throw new ArgumentException(I18n.T("Proxy 帳密不合法。"));
        return new(kind,host,port,user,password);
    }
    internal static bool SameRoute(ProxySettings? a,ProxySettings? b)=>a==null?b==null:b!=null&&a.Kind==b.Kind&&string.Equals(a.Host,b.Host,StringComparison.OrdinalIgnoreCase)&&a.Port==b.Port&&a.User==b.User;
    internal NetworkCredential? Credentials=>User.Length==0?null:new(User,Password);
    internal ProxyTypes SshType=>Kind=="socks5"?ProxyTypes.Socks5:ProxyTypes.Http;
    internal WebProxy Web()=>new(new UriBuilder(Kind,Host,Port).Uri){BypassProxyOnLocal=false,Credentials=Credentials};
    public override string ToString()=>$"{Kind} {Host}:{Port}";
}
