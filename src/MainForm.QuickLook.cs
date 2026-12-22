namespace MsSftp;

internal sealed partial class MainForm
{
    CancellationTokenSource? previewCancellation;
    QuickLook.Content? previewContent;
    string previewName="",previewStatus="",previewToken="";
    bool previewOpen;
    string previewOwner="";

    // Only the dedicated preview WebView receives tokenized memory resources.
    PreviewHttp.Response? PreviewResource(string uri,string method,string? range)
    {
        var content=previewContent;
        if(!previewOpen||content==null||previewToken.Length!=32||method is not ("GET" or "HEAD"))return null;
        if(content.Image is byte[] image&&uri==Origin+"preview-image/"+previewToken)
            return PreviewHttp.Create(image,content.Mime,method,null,false);
        if(content.Media is byte[] media&&uri==Origin+"preview-media/"+previewToken)
            return PreviewHttp.Create(media,content.Mime,method,range,true);
        return null;
    }
    void MutePreview(bool mute)
    {
        if(windows.TryGetValue("preview",out var w)&&!w.View.IsDisposed){
            try{if(w.View.CoreWebView2 is {} core)core.IsMuted=mute;}
            catch(System.Runtime.InteropServices.COMException){}catch(InvalidOperationException){}
        }
    }
    void MediaReady(System.Text.Json.JsonElement request)
    {
        // The trusted player has cleared its old source and loaded metadata for
        // this exact snapshot. An old event cannot unmute a subsequent preview.
        if(previewOpen&&previewContent?.Media!=null&&previewToken.Length==32&&
            request.TryGetProperty("url",out var uri)&&uri.ValueKind==System.Text.Json.JsonValueKind.String&&
            uri.GetString()==Origin+"preview-media/"+previewToken&&
            windows.TryGetValue("preview",out var w)&&w.Form.Visible)MutePreview(false);
    }
    void MediaRejected(System.Text.Json.JsonElement request)
    {
        if(!previewOpen||previewContent?.Media==null||previewToken.Length!=32||
            !request.TryGetProperty("url",out var url)||url.ValueKind!=System.Text.Json.JsonValueKind.String||
            url.GetString()!=Origin+"preview-media/"+previewToken||
            !request.TryGetProperty("reason",out var reason)||reason.ValueKind!=System.Text.Json.JsonValueKind.String)return;
        string? key=reason.GetString() switch{
            "dimensions"=>"影片尺寸超過快速預覽限制。",
            "decode"=>"此影音格式或編碼無法播放。",
            _=>null
        };
        if(key==null)return;
        MutePreview(true);previewContent=null;previewToken="";previewStatus=key;
        PublishPreview();
    }
    void PublishPreview()
    {
        var content=previewContent;
        To("preview",Pack("preview",new {
            name=previewName,status=previewStatus,kind=content?.Kind??"",text=content?.Text??"",
            image=content?.Image!=null&&previewOpen?Origin+"preview-image/"+previewToken:"",
            media=content?.Media!=null&&previewOpen?Origin+"preview-media/"+previewToken:"",
            bytes=content?.Bytes??0,width=content?.Width??0,height=content?.Height??0
        }));
    }
    void ClosePreview(bool restoreFocus=false)
    {
        string owner=previewOwner;previewOwner="";
        previewOpen=false;MutePreview(true);previewCancellation?.Cancel();
        previewContent=null;previewName=previewStatus=previewToken="";
        try{PublishPreview();}catch(System.Runtime.InteropServices.COMException){}catch(InvalidOperationException){}
        if(windows.TryGetValue("preview",out var w)&&!w.Form.IsDisposed)w.Form.Hide();
        PublishWindows();
        if(restoreFocus&&windows.TryGetValue(owner,out var source)&&source.Form.Visible)source.Form.Activate();
    }

    async Task RequestPreview(string id,System.Text.Json.JsonElement request)
    {
        if(!windows.TryGetValue(id,out var owner)||!owner.Form.Visible)return;
        if(previewOpen){ClosePreview();return;}
        if(busy||nativeExportInProgress)return;
        var selected=Selection(id);
        if(selected.Length!=1||!request.TryGetProperty("path",out var p)||p.ValueKind!=System.Text.Json.JsonValueKind.String||p.GetString()!=selected[0])return;
        bool local=id=="local";
        var matches=(local?locals:remotes).Where(e=>e.Path==selected[0]).ToArray();
        if(matches.Length!=1||matches[0].Directory||!matches[0].Regular||matches[0].Name==".."||(!local&&!Connected))return;
        var item=matches[0];var name=item.Name;
        var kind=QuickLook.Kind(name);
        // Reject cache files and unsafe paths, and never resolve an arbitrary URL supplied by the renderer.
        if(SecurityHardening.Suspicious(name)||(local&&IsExportCachePath(item.Path)))return;
        previewOpen=true;previewOwner=id;previewName=SecurityHardening.Visible(name);previewStatus="正在載入預覽…";
        previewContent=null;previewToken="";
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(QuickLookMedia.IsMedia(kind)?180:45));
        previewCancellation=cts;cancellation=cts;SetBusy(true);
        try{
            await Toggle("preview");
            if(!previewOpen||cts.IsCancellationRequested)return;
            MutePreview(true);
            if(windows.TryGetValue("preview",out var w)){w.Form.Activate();w.View.Focus();}
            if(kind.Length==0)throw new QuickLook.Rejected("此檔案類型尚不支援快速預覽。");
            int limit=QuickLook.Limit(kind);
            QuickLook.CheckLength(item.Size,limit);
            var server=settings;var other=alternate;var ct=cts.Token;
            var result=await Task.Run(()=>{
                byte[] bytes=local?QuickLook.Local(item.Path,limit,ct):
                    server!=null?QuickLook.Sftp(server,item.Path,limit,ct):
                    other!.Preview(item.Path,item.Size,limit,ct);
                ct.ThrowIfCancellationRequested();
                return QuickLook.Decode(kind,bytes);
            });
            if(!previewOpen||cts.IsCancellationRequested)return;
            previewContent=result;previewStatus="";previewToken=Guid.NewGuid().ToString("N");PublishPreview();
        }
        catch(QuickLook.Rejected ex){if(previewOpen){previewStatus=ex.Key;PublishPreview();}}
        catch(OperationCanceledException){if(previewOpen){previewStatus="預覽已取消或逾時。";PublishPreview();}}
        catch(Exception){if(previewOpen){if(!windows.ContainsKey("preview")){ClosePreview();Log(I18n.T("無法讀取快速預覽。"),"warn");}else{previewStatus="無法讀取快速預覽。";PublishPreview();}}}
        finally{
            previewCancellation=null;cancellation=null;SetBusy(false);
            // Deadline may have expired during a synchronous library call.
            if(previewOpen&&previewContent==null&&previewStatus=="正在載入預覽…"){
                previewStatus="預覽已取消或逾時。";PublishPreview();
            }
        }
    }
}
