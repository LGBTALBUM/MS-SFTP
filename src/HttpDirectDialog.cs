using System.Text.Json;

namespace MsSftp;

internal sealed partial class MainForm
{
    void PublishUrlOptions()=>To("url",Pack("urlOptions",new {
        down=currentOptions.Down,chunk=currentOptions.Chunk,resume=currentOptions.Resume,verify=currentOptions.Verify,
        hasProxy=advanced.ProxyKind!="direct"
    }));

    async Task DownloadUrl(JsonElement request)
    {
        if(busy||!windows.TryGetValue("url",out var active)||!active.Form.Visible)return;
        // Only the URL window may submit this action; source/permissions are
        // checked in Receive. Never place the URL or digest in snapshots/logs.
        string input=Str(request,"url"),digest=Str(request,"sha256").Trim();
        int workerCount=Int(request,"workers",1,64);
        long chunkBytes=(long)Int(request,"chunk",1,256)*1048576L;
        bool resumeEnabled=request.GetProperty("resume").GetBoolean(),verifyEnabled=request.GetProperty("verify").GetBoolean();
        bool useProxy=request.GetProperty("proxy").GetBoolean();
        byte[]? expected=null;
        if(digest.Length!=0){
            if(digest.Length!=64||!digest.All(Uri.IsHexDigit)){To("url",Pack("urlNotice",new {message=I18n.T("SHA-256 必須為 64 位十六進位字元。")}));return;}
            expected=Convert.FromHexString(digest);
        }
        try{HttpDirectDownload.ParseUrl(input);}
        catch(HttpDirectDownload.Rejected ex){To("url",Pack("urlNotice",new {message=ex.Message}));return;}
        if(useProxy&&advanced.ProxyKind=="direct"){To("url",Pack("urlNotice",new {message=I18n.T("請先在進階設定中設定 Proxy。")}));return;}
        ProxySettings? route=useProxy?ProxySettings.Create("https",advanced.ProxyKind,advanced.ProxyHost,advanced.ProxyPort,advanced.ProxyUser,advanced.ProxyPassword):null;
        To("url",Pack("urlNotice",new {message=""}));
        using var cts=new CancellationTokenSource(TransferBudget.JobDeadline);
        directUrlActive=true;cancellation=cts;SetBusy(true);
        TransferState? st=null;
        try{
            Log(I18n.T("正在檢查 HTTP 檔案…"));
            using var session=await Task.Run(()=>HttpDirectDownload.Open(input,route,cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            using var save=new SaveFileDialog{Title=I18n.T("從 URL 下載"),FileName=session.Name,AddExtension=false,
                CheckPathExists=true,ValidateNames=true,OverwritePrompt=false,RestoreDirectory=true,Filter=I18n.T("所有檔案")+" (*.*)|*.*"};
            if(DialogDirectory(false) is {} initial)save.InitialDirectory=initial;
            IWin32Window owner=windows.TryGetValue("url",out var urlWindow)&&urlWindow.Form.Visible?urlWindow.Form:this;
            if(save.ShowDialog(owner)!=DialogResult.OK)return;
            string dest=Path.GetFullPath(save.FileName);
            if(IsExportCachePath(dest)||!SafeWindowsName(Path.GetFileName(dest))||FolderTransfer.LocalExists(dest))throw new HttpDirectDownload.Rejected(I18n.T("目的檔案已存在或檔名不安全。"));
            cts.Token.ThrowIfCancellationRequested();
            string parent=Path.GetDirectoryName(dest)!;
            FolderTransfer.CheckLocal(parent,true);
            RememberDialogDirectory(parent,false);
            if(!backgrounded&&(!windows.TryGetValue("transfer",out var w)||!w.Form.Visible))await Toggle("transfer");
            To("url",Pack("urlAccepted",new{}));
            st=new TransferState(session.Ranged?workerCount:1);transfer=st;previous=new long[st.Workers.Length];lastStates=new string[st.Workers.Length];lastTick=System.Diagnostics.Stopwatch.GetTimestamp();lastPhase="";
            Send("job",new {index=1,count=1,name=Path.GetFileName(dest),up=false});
            await Task.Run(()=>session.Run(dest,chunkBytes,resumeEnabled,verifyEnabled,expected,st,cts.Token));
            Log(I18n.T("完成：")+Path.GetFileName(dest),"ok");
            try{if(Directory.Exists(localDir))LoadLocal(localDir);}catch(Exception ex){Log(I18n.T("刷新失敗：")+ex.Message,"warn");}
        }catch(OperationCanceledException){Log(I18n.T("傳輸已取消。"),"warn");}
        catch(HttpDirectDownload.Rejected ex){Log(ex.Message,"error");To("url",Pack("urlNotice",new {message=ex.Message}));}
        catch(Exception){string message=I18n.T("HTTP 下載失敗；請檢查連線、磁碟空間及目的檔案。");Log(message,"error");To("url",Pack("urlNotice",new {message}));}
        finally{
            if(st!=null){TickStats();FinishTraffic(st);transfer=null;}
            directUrlActive=false;cancellation=null;SetBusy(false);
        }
    }
}
