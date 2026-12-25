using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MsSftp;

internal sealed record SavedLogin(Guid Id,LoginProfile Profile);
internal sealed record UserSettings(int Schema,List<SavedLogin> Profiles,Guid? LastId,MainForm.AdvancedDraft Advanced,MainForm.Options Options,string? LastDownloadDirectory=null,string? LastUploadDirectory=null)
{
    internal static UserSettings Empty()=>new(1,[],null,new(),new(8,8,16,false,true,false));
}

internal static class UserSettingsStore
{
    const int MaximumProfiles=256, MaximumBytes=4*1024*1024;
    static string FileName(string dir)=>Path.Combine(dir,"settings.dpapi");
    // Bind to the primary identity and the authorised route; a saved secret
    // must never silently follow an edited host, proxy or secondary endpoint.
    internal static bool SamePrimary(LoginProfile a,LoginProfile b)=>a.Protocol==b.Protocol&&
        string.Equals(a.Host,b.Host,StringComparison.OrdinalIgnoreCase)&&a.Port==b.Port&&
        a.User==b.User&&a.Root==b.Root&&a.KeyPath==b.KeyPath;
    internal static bool SameLoginRoute(LoginProfile a,LoginProfile b)=>SamePrimary(a,b)&&
        string.Equals(a.SecondaryHost,b.SecondaryHost,StringComparison.OrdinalIgnoreCase)&&
        (a.SecondaryHost.Length==0||a.SecondaryPort==b.SecondaryPort)&&ProxySettings.SameRoute(a.Proxy,b.Proxy);
    static LoginProfile WithoutProxySecret(LoginProfile p)=>p with {Proxy=p.Proxy is {} proxy?proxy with {Password=""}:null};
    static T Locked<T>(string dir,Func<T> action)
    {
        string name="Local\\MS-SFTP-settings-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dir).ToUpperInvariant())));
        using var mutex=new Mutex(false,name);
        bool held=false;
        try{
            try{held=mutex.WaitOne(TimeSpan.FromSeconds(5));}catch(AbandonedMutexException){held=true;}
            if(!held)throw new IOException("Settings database is busy.");
            return action();
        }finally{if(held)mutex.ReleaseMutex();}
    }
    static UserSettings Read(string dir)
    {
        string path=FileName(dir);
        if(!File.Exists(path)){
            var old=CredentialStore.Load(dir);
            if(old==null)return UserSettings.Empty();
            var id=Guid.NewGuid();
            var migrated=UserSettings.Empty() with {Profiles=[new(id,WithoutProxySecret(old))],LastId=id,
                Advanced=new(old.SecondaryHost,old.SecondaryPort,old.Proxy?.Kind??"direct",old.Proxy?.Host??"",
                    old.Proxy?.Port??1080,old.Proxy?.User??"",old.Proxy?.Password??"")};
            Write(dir,migrated);
            CredentialStore.Forget(dir);
            return migrated;
        }
        if(new FileInfo(path).Length>MaximumBytes)throw new IOException("Settings database exceeds limit.");
        byte[] clear=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        try{
            var state=JsonSerializer.Deserialize<UserSettings>(clear)??throw new IOException("Invalid settings database.");
            if(state.Schema!=1||state.Profiles==null||state.Advanced==null||state.Options==null||
                state.Profiles.Count>MaximumProfiles||state.Profiles.Any(p=>p==null||p.Id==Guid.Empty||p.Profile==null)||
                state.Profiles.Select(p=>p.Id).Distinct().Count()!=state.Profiles.Count||
                (state.LastId.HasValue&&!state.Profiles.Any(p=>p.Id==state.LastId))||
                state.Options.Up is <1 or >64||state.Options.Down is <1 or >64||state.Options.Chunk is <1 or >256||
                (state.Options.AutoHash&&(!state.Options.Verify||!state.Options.ServerHash))||
                state.Advanced.SecondaryPort is <1 or >65535||state.Advanced.ProxyPort is <1 or >65535)
                throw new IOException("Invalid settings database.");
            // A legacy file left by interrupted migration is no longer authoritative.
            if(File.Exists(Path.Combine(dir,"login.dpapi")))CredentialStore.Forget(dir);
            return state;
        }finally{CryptographicOperations.ZeroMemory(clear);}
    }
    static void Write(string dir,UserSettings state)
    {
        Directory.CreateDirectory(dir);
        string path=FileName(dir),tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        byte[] clear=JsonSerializer.SerializeToUtf8Bytes(state);
        try{
            if(clear.Length>MaximumBytes-1024)throw new IOException("Settings database exceeds limit.");
            byte[] encrypted=ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser);
            if(encrypted.Length>MaximumBytes)throw new IOException("Settings database exceeds limit.");
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(encrypted);output.Flush(true);}
            File.Move(tmp,path,true);
        }finally{CryptographicOperations.ZeroMemory(clear);if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static UserSettings Load(string dir)=>Locked(dir,()=>Read(dir));
    internal static UserSettings SaveAdvanced(string dir,MainForm.AdvancedDraft advanced,MainForm.Options options)=>Locked(dir,()=>{
        var state=Read(dir) with {Advanced=advanced,Options=options};
        Write(dir,state);return state;
    });
    internal static UserSettings SaveDialogDirectory(string dir,string directory,bool upload)=>Locked(dir,()=>{
        // Only paths accepted by the local native picker reach this method.
        // Do not overwrite profiles, advanced settings or the opposite direction.
        var state=Read(dir);
        if(string.Equals(upload?state.LastUploadDirectory:state.LastDownloadDirectory,directory,StringComparison.OrdinalIgnoreCase))return state;
        state=upload?state with {LastUploadDirectory=directory}:state with {LastDownloadDirectory=directory};
        Write(dir,state);return state;
    });
    internal static SavedLogin SaveLogin(string dir,LoginProfile profile)=>Locked(dir,()=>{
        var state=Read(dir);var existing=state.Profiles.FirstOrDefault(p=>SamePrimary(p.Profile,profile));
        if(existing==null&&state.Profiles.Count>=MaximumProfiles)throw new IOException(I18n.T("儲存的連線已達上限。"));
        var saved=new SavedLogin(existing?.Id??Guid.NewGuid(),WithoutProxySecret(profile));
        var list=state.Profiles.Where(p=>p.Id!=saved.Id).Prepend(saved).ToList();
        Write(dir,state with {Profiles=list,LastId=saved.Id});return saved;
    });
    internal static UserSettings Select(string dir,Guid? id)=>Locked(dir,()=>{
        var state=Read(dir);
        if(id.HasValue&&!state.Profiles.Any(p=>p.Id==id))throw new IOException(I18n.T("找不到儲存的連線。"));
        if(state.LastId==id)return state;
        state=state with {LastId=id};Write(dir,state);return state;
    });
    internal static UserSettings Remove(string dir,Guid id)=>Locked(dir,()=>{
        var state=Read(dir);
        if(!state.Profiles.Any(p=>p.Id==id))throw new IOException(I18n.T("找不到儲存的連線。"));
        state=state with {Profiles=state.Profiles.Where(p=>p.Id!=id).ToList(),LastId=state.LastId==id?null:state.LastId};
        Write(dir,state);return state;
    });
}
