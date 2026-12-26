using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MsSftp;

internal sealed partial class MainForm
{
    static readonly Icon AppIcon = LoadAppIcon();
    static Icon LoadAppIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("MsSftp.AppIcon.ico")
            ?? throw new InvalidOperationException(I18n.T("Missing application icon."));
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    readonly Dictionary<string, string[]> exportSelections = new();
    readonly Dictionary<string, (Label Handle, Button? Prepare, Button? Clear)> exportBars = new();
    string[] preparedRemote = [], preparedFiles = [];
    bool nativeExportInProgress;
    DragCache? dragCache;
    DragCache Cache => dragCache ??= new DragCache(ExportCache);
    string? preparedFolder;
    bool preparedAdvertised;
    bool cacheRefreshRunning;
    long lastCacheRefresh;
    void RefreshCache(bool force=false)
    {
        if(closing||cacheRefreshRunning||nativeExportInProgress)return;
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if(!force&&System.Diagnostics.Stopwatch.GetElapsedTime(lastCacheRefresh,now)<TimeSpan.FromSeconds(5))return;
        lastCacheRefresh=now;cacheRefreshRunning=true;
        var cache=Cache;bool sweep=!busy;
        _=RefreshAsync();
        async Task RefreshAsync(){
            try{
                var result=await Task.Run(()=>{int removed=sweep?cache.Sweep(TransferBudget.CacheTtl):0;return (removed,status:TransferBudget.GetCacheStatus());});
                if(closing||IsDisposed)return;
                if(result.removed>0)Log(I18n.F("已回收 {0} 個拖曳暫存資料夾。",result.removed));
                Send("cache",result.status);
            }catch(Exception){if(!closing&&!IsDisposed)Send("cache",new {unavailable=true});}
            finally{cacheRefreshRunning=false;}
        }
    }
    void ReleasePrepared(bool advertised=false,bool confirmed=false)
    {
        if(preparedFolder!=null)Cache.Release(preparedFolder,advertised||preparedAdvertised,confirmed);
        preparedFolder=null;preparedRemote=[];preparedFiles=[];preparedAdvertised=false;
    }
    void ClearPreparedAfterConfirmation()
    {
        if(busy||nativeExportInProgress||preparedFolder==null)return;
        SetBusy(true);try{
        if(MessageBox.Show(this,I18n.T("請先確認目的檔案已完整複製，且接收程式已停止讀取。現在清除這批拖曳暫存？"),
            I18n.T("清除拖曳暫存"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        ReleasePrepared(confirmed:true);UpdateExportControls();RefreshCache(true);
        Log(I18n.T("已排程清除這批拖曳暫存。"),"ok");
        }finally{SetBusy(false);}
    }
    void PreflightExport(Entry[] entries)
    {
        foreach(var entry in entries.Where(x=>SecurityHardening.Suspicious(x.Name)))Log(I18n.F("檔名包含不可見或方向控制字元：{0}",SecurityHardening.Visible(entry.Name)),"warn");
        Cache.EnsureRoot();Cache.Sweep(TransferBudget.CacheTtl);
        if(entries.Any(x=>x.Size<0))Log(I18n.T("部分檔案大小未知；傳輸期間仍會限制暫存容量。"),"warn");
        TransferBudget.CheckExportSelection(entries.Select(x=>x.Size),settings==null&&currentOptions.Verify);
    }
    string? activeNativeSide;
    Entry[] activeNativeEntries = [];
    (List<Job> Jobs,bool Up,bool Move)? pendingNativeDrop;
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    bool CanInternalNativeDrop(string side) => nativeExportInProgress && activeNativeSide is not null && activeNativeSide != side && Connected && !busy;
    void AcceptInternalNativeDrop(string side,bool move)
    {
        if(!CanInternalNativeDrop(side))return;
        bool up=side=="remote";
        pendingNativeDrop=(activeNativeEntries.Select(x=>MakeJob(x,up)).ToList(),up,move);
    }
    void RequestRowDrag(string side,JsonElement e)
    {
        if(busy||nativeExportInProgress||(side=="remote"&&!Connected))return;
        SetSelection(side,e);
        var paths=Selection(side).ToArray();
        if(paths.Length==0)return;
        // Leave the WebView message callback before entering OLE's nested message loop.
        BeginInvoke(new Action(()=>{
            if(busy||nativeExportInProgress||!Selection(side).SequenceEqual(paths)||(GetAsyncKeyState(1)&0x8000)==0){Log(I18n.T("原生拖曳未開始：滑鼠已放開或選取已變更。"),"warn");return;}
            try{ReleaseCapture();BeginNativeExport(windows[side].Form,side,side=="remote"&&RemotePrepared);}catch(Exception ex){Log(I18n.T("原生拖出失敗：")+ex.Message,"error");}
        }));
    }
    string ExportCache => TransferBudget.DragCachePath;

    bool IsExportCachePath(string path)
    {
        return Under(ExportCache)||Under(Path.Combine(dataDir,"drag-cache"));
        bool Under(string root){string relative=Path.GetRelativePath(root,path);return relative=="."||(!Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal));}
    }
    string[] Selection(string side) => exportSelections.GetValueOrDefault(side) ?? [];
    void ClearExportSelection(string side)
    {
        exportSelections.Remove(side);
        if (side == "remote") { ReleasePrepared(); }
        UpdateExportControls();
    }
    void SetSelection(string side, JsonElement e)
    {
        // Only the visible file list can designate source entries; never accept arbitrary web paths.
        var entries = side == "local" ? locals : remotes;
        var requested=e.GetProperty("paths").EnumerateArray().Select(x=>x.GetString()??"").ToArray();
        // Never silently export only the file subset of a mixed folder selection.
        if(requested.Any(p=>entries.Any(x=>x.Path==p&&x.Directory))){ClearExportSelection(side);return;}
        var paths = requested
            .Where(p => entries.Any(x => x.Path == p && !x.Directory && x.Regular))
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (side == "remote" && !paths.SequenceEqual(Selection(side)))
        { ReleasePrepared(); }
        exportSelections[side] = paths;
        UpdateExportControls();
    }
    bool RemotePrepared => preparedFiles.Length > 0 && preparedRemote.SequenceEqual(Selection("remote"))
        && preparedFiles.All(File.Exists);

    void UpdateExportControls()
    {
        foreach (var (side, controls) in exportBars)
        {
            if (controls.Handle.IsDisposed) continue;
            int count = Selection(side).Length;
            bool remote = side == "remote";
            bool allowed = !busy && !nativeExportInProgress && count > 0 && (!remote || Connected);
            controls.Handle.Enabled = allowed;
            controls.Handle.Cursor = allowed ? Cursors.Hand : Cursors.Default;
            controls.Handle.Text = count == 0 ? I18n.T("選取檔案後，可拖出至檔案總管") : remote && !RemotePrepared
                ? I18n.F("已選 {0} 個 · 拖出前將先安全暫存", count) : I18n.F("⠿ 拖出 {0} 個檔案至 Explorer（複製）", count);
            if (controls.Prepare is { } b) { b.Enabled = !busy && !nativeExportInProgress && Connected && count > 0; b.Text=I18n.T("準備拖出"); b.Width=Math.Max(90,TextRenderer.MeasureText(b.Text,b.Font).Width+18); }
            if (controls.Clear is { } clear) {clear.Enabled=!busy&&!nativeExportInProgress&&preparedFolder!=null;clear.Text=I18n.T("清除暫存");clear.Width=Math.Max(90,TextRenderer.MeasureText(clear.Text,clear.Font).Width+18);}
        }
    }
    void AddExportBar(Form form, string side)
    {
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(5), BackColor = AppTheme.Strip };
        var label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true,
            ForeColor = AppTheme.Ink, BackColor = AppTheme.AccentSurface };
        panel.Controls.Add(label);
        Button? prepare = null, clear = null;
        if (side == "remote")
        {
            prepare = new Button { Dock = DockStyle.Right, Width = 112, Text = I18n.T("準備拖出"), FlatStyle = FlatStyle.Flat,
                BackColor = AppTheme.ButtonSurface, ForeColor = AppTheme.Ink };
            AppTheme.ApplyButton(prepare);
            panel.Controls.Add(prepare); prepare.SendToBack();
            prepare.Click += async (_, _) => { try { await PrepareRemoteExport(); } catch (Exception ex) { Log(I18n.T("準備拖出失敗：") + ex.Message, "error"); } };
            clear=new Button {Dock=DockStyle.Right,Width=90,Text=I18n.T("清除暫存"),FlatStyle=FlatStyle.Flat,
                BackColor=AppTheme.ButtonSurface,ForeColor=AppTheme.Ink};
            AppTheme.ApplyButton(clear);
            panel.Controls.Add(clear);clear.SendToBack();
            clear.Click+=(_,_)=>ClearPreparedAfterConfirmation();
        }
        Point? start = null;
        label.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && label.Enabled) { start = e.Location; label.Capture = true; } };
        label.MouseUp += (_, _) => { start = null; label.Capture = false; };
        label.MouseCaptureChanged += (_, _) => { if (!label.Capture) start = null; };
        label.MouseMove += (_, e) => {
            if (start is not Point origin || (e.Button & MouseButtons.Left) == 0) return;
            Size threshold = SystemInformation.DragSize;
            if (Math.Abs(e.X-origin.X) < Math.Max(1, threshold.Width/2) && Math.Abs(e.Y-origin.Y) < Math.Max(1, threshold.Height/2)) return;
            start = null; label.Capture = false;
            try { BeginNativeExport(label, side, side=="remote" && RemotePrepared); } catch (Exception ex) { Log(I18n.T("拖出失敗：") + ex.Message, "error"); }
        };
        exportBars[side] = (label, prepare, clear);
        form.Controls.Add(panel); panel.SendToBack();
        UpdateExportControls();
    }
    async Task PrepareRemoteExport()
    {
        if (exitRequested || busy || nativeExportInProgress || !Connected) return;
        if(RemotePrepared){UpdateExportControls();return;}
        var selected = Selection("remote").ToArray();
        if (selected.Length == 0) return;
        var entries = selected.Select(path => remotes.Single(x => x.Path == path && x.Regular && !x.Directory)).ToArray();
        if (entries.Any(x => !SafeWindowsName(x.Name) || SecurityHardening.Suspicious(x.Name))) throw new IOException(I18n.T("選取項目含不相容的 Windows 檔名。"));
        if (entries.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new IOException(I18n.T("選取項目包含 Windows 上同名的檔案。"));
        ReleasePrepared(); UpdateExportControls();
        PreflightExport(entries);
        string folder = Cache.CreateFolder();
        Directory.CreateDirectory(folder);
        var jobs = entries.Select(x => new Job(Path.Combine(folder, x.Name), x.Path)).ToList();
        Log(I18n.T("準備拖出至 Explorer：下載至本機暫存；不刪除遠端來源。"));
        bool keep = false;
        try
        {
            if (!await TransferJobs(jobs, false, currentOptions, export:true)) return;
            if (!selected.SequenceEqual(Selection("remote")) || !Connected) return;
            preparedRemote = selected; preparedFiles = jobs.Select(x => x.Local).ToArray(); preparedFolder=folder; keep = true;
            Log(I18n.T("拖出已準備完成：拖曳遠端窗口底部的粉色區域至 Explorer。"), "ok");
        }
        finally
        {
            if (!keep) Cache.Release(folder);
            UpdateExportControls();RefreshCache(true);
        }
    }
    void BeginNativeExport(Control control, string side, bool usePrepared)
    {
        if(exitRequested||busy||nativeExportInProgress)return;
        var entries=(side=="remote"?remotes:locals).Where(x=>Selection(side).Contains(x.Path)&&!x.Directory&&x.Regular).ToArray();
        if(entries.Length==0)return;
        if(side=="remote"&&!Connected)return;
        nativeExportInProgress=true;activeNativeSide=side;activeNativeEntries=entries;pendingNativeDrop=null;
        UpdateExportControls();
        bool accepted=false;
        try
        {
            if(Application.OleRequired()!=System.Threading.ApartmentState.STA)throw new InvalidOperationException(I18n.T("OLE 需要 STA 執行緒。"));
            if(side=="remote"&&!usePrepared)
            {
                // Explorer must receive real files with their ADS. Prepare asynchronously
                // outside the OLE loop, then the user can drag the marked files.
                BeginInvoke(new Action(async ()=>{try{await PrepareRemoteExport();}catch(Exception ex){Log(ex.Message,"error");}}));
                return;
            }
            string[] paths=side=="remote"?preparedFiles.ToArray():entries.Select(x=>x.Path).ToArray();
            if(side=="local")foreach(string path in paths)FolderTransfer.CheckLocal(path,false);
            if(paths.Length==0||paths.Any(p=>!Path.IsPathFullyQualified(p)||!File.Exists(p)))throw new IOException(I18n.T("檔案已不存在或尚未準備完成。"));
            if(side=="remote")foreach(string path in paths)SecurityHardening.RequireInternetZone(path);
            var data=new DataObject();data.SetData(DataFormats.FileDrop,false,paths);
            uint effect;
            if(side=="remote"&&usePrepared){
                // CF_HDROP may be read after DoDragDrop returns. Retain the prepared
                // files for repeat drags and give external readers the full TTL.
                preparedAdvertised=true;
                if(preparedFolder!=null)Cache.Release(preparedFolder,deferred:true);
            }
            effect=(uint)control.DoDragDrop(data,DragDropEffects.Copy);
            Log(effect==1?I18n.T("OLE 目標接受複製；外部目標的最終寫入由目標程式處理。"):I18n.T("OLE 拖曳已取消或未被接受；原檔保留。"));
            accepted=effect==1;
        }
        finally
        {
            nativeExportInProgress=false;activeNativeSide=null;activeNativeEntries=[];
            UpdateExportControls();
            var pending=pendingNativeDrop;pendingNativeDrop=null;
            // Publish queued COM logs only once the OLE call and callback have unwound.
            BeginInvoke(new Action(FlushLogs));
            if(accepted && pending is {} job)BeginInvoke(new Action(async ()=>{try{if(!busy&&Connected)await TransferJobs(job.Jobs,job.Up,currentOptions,job.Move);}catch(Exception ex){Log(ex.Message,"error");}}));
        }
    }
}
