using System.Security.Cryptography;
using System.Text.Json;
namespace MsSftp;
internal sealed record LoginProfile(string Protocol,string Host,int Port,string User,string Password,string Root,ProxySettings? Proxy=null,string SecondaryHost="",int SecondaryPort=22,string KeyPath="");
internal static class CredentialStore
{
    static string FileName(string dir)=>Path.Combine(dir,"login.dpapi");
    public static LoginProfile? Load(string dir)
    {
        if(!File.Exists(FileName(dir)))return null;
        using var input=new FileStream(FileName(dir),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >4*1024*1024)throw new IOException("Invalid legacy settings size.");
        byte[] encrypted=new byte[(int)input.Length];input.ReadExactly(encrypted);
        var clear=ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser);
        try{return JsonSerializer.Deserialize<LoginProfile>(clear);} finally{CryptographicOperations.ZeroMemory(clear);}
    }
    public static void Save(string dir,LoginProfile profile)
    {
        var clear=JsonSerializer.SerializeToUtf8Bytes(profile); string tmp=FileName(dir)+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllBytes(tmp,ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser));File.Move(tmp,FileName(dir),true);}
        finally{CryptographicOperations.ZeroMemory(clear);if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static void Forget(string dir)=>File.Delete(FileName(dir));
}
