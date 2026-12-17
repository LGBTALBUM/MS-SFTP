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
    readonly Dictionary<string, (Label Handle, Button? Prepare)> exportBars = new();
    string[] preparedRemote = [], preparedFiles = [];
    bool nativeExportInProgress;
    DragCache? dragCache;
    DragCache Cache => dragCache ??= new DragCache(ExportCache);
    VirtualFileDrop? shellOperation;
    StreamingExport? shellStreaming;
    Func<string?>? shellFolder;
    string? preparedFolder;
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
    void ReleasePrepared(bool advertised=false)
    {
        if(preparedFolder!=null)Cache.Release(preparedFolder,advertised);
        preparedFolder=null;preparedRemote=[];preparedFiles=[];
    }
    void PreflightExport(Entry[] entries)
    {
        foreach(var entry in entries.Where(x=>SecurityHardening.Suspicious(x.Name)))Log(I18n.F("檔名包含不可見或方向控制字元：{0}",SecurityHardening.Visible(entry.Name)),"warn");
        Cache.EnsureRoot();Cache.Sweep(TransferBudget.CacheTtl);
        if(entries.Any(x=>x.Size<0))Log(I18n.T("部分檔案大小未知；傳輸期間仍會限制暫存容量。"),"warn");
        TransferBudget.CheckExportSelection(entries.Select(x=>x.Size),settings==null&&currentOptions.Verify&&!currentOptions.ServerHash);
    }
    CancellationTokenSource? shellCancellation;
    readonly ConcurrentQueue<Action> shellUiEvents = new();
    void ShellLog(string message,string level="info") => EnqueueLog(message,level);
    // Only the UI thread drains these actions after DoDragDrop returns. COM callbacks never access WebView2.
    void PollShellExport()
    {
        if(nativeExportInProgress||shellOperation is not {} operation)return;
        while(shellUiEvents.TryDequeue(out var action))action();
        if(operation.ExpireIfNeeded(shellCancellation?.IsCancellationRequested==true,TransferBudget.OleEndWait)){
            shellCancellation?.Cancel();
            Log(I18n.T("OLE 工作階段已失效；拒絕新的檔案內容請求，等待現有 I/O 結束。"),"warn");
        }
        if(operation.HasOutstandingWork)return;
        // An EndOperation can race the first drain; flush any final transfer updates.
        while(shellUiEvents.TryDequeue(out var finalAction))finalAction();
        shellOperation=null;
        if(shellStreaming is {} streaming){shellStreaming=null;if(transfer is {} active)EndShellStats(active);_ = Task.Run(streaming.Dispose);}
        if(shellFolder?.Invoke() is {} completedFolder)Cache.Release(completedFolder,operation.Expired);
        shellFolder=null;
        cancellation=null;shellCancellation?.Dispose();shellCancellation=null;
        SetBusy(false);FlushLogs();RefreshCache(true);
    }
    void BeginShellStats(TransferState st,int index,int count,string name)
    {
        transfer=st;previous=new long[st.Workers.Length];lastStates=new string[st.Workers.Length];lastTick=System.Diagnostics.Stopwatch.GetTimestamp();lastPhase="";
        Send("job",new {index,count,name,up=false});
    }
    void EndShellStats(TransferState st)
    {
        if(ReferenceEquals(transfer,st)){TickStats();transfer=null;}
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
            try{ReleaseCapture();BeginNativeExport(windows[side].Form,side,false);}catch(Exception ex){Log(I18n.T("原生拖出失敗：")+ex.Message,"error");}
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
        var paths = e.GetProperty("paths").EnumerateArray().Select(x => x.GetString() ?? "")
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
                ? I18n.F("已選 {0} 個 · 直接拖出（Virtual File）", count) : I18n.F("⠿ 拖出 {0} 個檔案至 Explorer（複製）", count);
            if (controls.Prepare is { } b) { b.Enabled = !busy && !nativeExportInProgress && Connected && count > 0; b.Text=I18n.T("相容模式暫存"); b.Width=Math.Max(112,TextRenderer.MeasureText(b.Text,b.Font).Width+18); }
        }
    }
    void AddExportBar(Form form, string side)
    {
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(5), BackColor = Color.FromArgb(255, 239, 247) };
        var label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true,
            ForeColor = Color.FromArgb(125, 85, 112), BackColor = Color.FromArgb(255, 226, 240) };
        panel.Controls.Add(label);
        Button? prepare = null;
        if (side == "remote")
        {
            prepare = new Button { Dock = DockStyle.Right, Width = 112, Text = I18n.T("相容模式暫存"), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 241, 247), ForeColor = Color.FromArgb(125, 85, 112) };
            prepare.FlatAppearance.BorderColor = Color.FromArgb(230, 167, 201);
            panel.Controls.Add(prepare); prepare.SendToBack();
            prepare.Click += async (_, _) => { try { await PrepareRemoteExport(); } catch (Exception ex) { Log(I18n.T("準備拖出失敗：") + ex.Message, "error"); } };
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
        exportBars[side] = (label, prepare);
        form.Controls.Add(panel); panel.SendToBack();
        UpdateExportControls();
    }
    async Task PrepareRemoteExport()
    {
        if (busy || nativeExportInProgress || !Connected) return;
        var selected = Selection("remote").ToArray();
        if (selected.Length == 0) return;
        var entries = selected.Select(path => remotes.Single(x => x.Path == path && x.Regular && !x.Directory)).ToArray();
        if (entries.Any(x => !SafeWindowsName(x.Name))) throw new IOException(I18n.T("選取項目含不相容的 Windows 檔名。"));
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
        if(busy||nativeExportInProgress)return;
        var entries=(side=="remote"?remotes:locals).Where(x=>Selection(side).Contains(x.Path)&&!x.Directory&&x.Regular).ToArray();
        if(entries.Length==0)return;
        if(side=="remote"&&!Connected)return;
        nativeExportInProgress=true;activeNativeSide=side;activeNativeEntries=entries;pendingNativeDrop=null;
        UpdateExportControls();
        bool accepted=false;
        StreamingExport? streaming=null; VirtualFileDrop? virtualData=null; CancellationTokenSource? dragCancellation=null; Func<string?>? virtualFolder=null;
        try
        {
            if(Application.OleRequired()!=System.Threading.ApartmentState.STA)throw new InvalidOperationException(I18n.T("OLE 需要 STA 執行緒。"));
            uint effect;
            if(side=="remote"&&!usePrepared)
            {
                if(entries.Any(x=>!SafeWindowsName(x.Name)||x.Name.Length>259)||entries.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Length)
                    throw new IOException(I18n.T("檔名不相容 Windows，或有重複名稱。"));
                var s=settings;var other=alternate;var opt=currentOptions;
                ReleasePrepared();
                // Before the OLE loop, reclaim only eligible cache and budget all known files.
                // If cache is full, internal native drop can still work: only FileContents fails.
                bool streamDirect=TransferBudget.StreamingDragExport&&!opt.Verify&&(s!=null||other is SmbRemote)&&entries.All(x=>x.Size>=0);
                IOException? preflightError=null;
                try{
                    if(streamDirect){TransferBudget.CheckStreamingSelection(entries.Select(x=>x.Size));foreach(var entry in entries.Where(x=>SecurityHardening.Suspicious(x.Name)))Log(I18n.F("檔名包含不可見或方向控制字元：{0}",SecurityHardening.Visible(entry.Name)),"warn");}
                    else PreflightExport(entries);
                }catch(IOException ex){preflightError=ex;Log(ex.Message,"warn");}
                string? folder=null;virtualFolder=()=>Volatile.Read(ref folder);
                // COM may request the same index more than once; share one download result.
                var materialized=new ConcurrentDictionary<int,Lazy<string>>();
                var source=new VirtualDropSource();
                var gate=new object();
                var cts=new CancellationTokenSource(TransferBudget.JobDeadline);dragCancellation=cts;
                string Materialize(int index) => materialized.GetOrAdd(index,
                    i=>new Lazy<string>(()=>DownloadForShell(i),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
                string DownloadForShell(int index)
                {
                    lock(gate) {
                    cts.Token.ThrowIfCancellationRequested();
                    if(preflightError!=null)throw preflightError;
                    // Lazily create the folder only if the external target requests data.
                    folder??=Cache.CreateFolder();
                    var entry=entries[index];
                    string destination=Path.Combine(folder,entry.Name);
                    ShellLog(I18n.T("Virtual FileContents：開始下載 ")+entry.Name);
                    var st=new TransferState(s!=null?opt.Down:1);
                    shellUiEvents.Enqueue(()=>BeginShellStats(st,index+1,entries.Length,entry.Name));
                    try {
                    // No UI-context continuation inside IDataObject.GetData, sync or async.
                    Task.Run(async ()=>{
                        if(s!=null)await TransferEngine.RunAsync(s,destination,entry.Path,false,(long)opt.Chunk*1048576,opt.Verify,st,cts.Token,null,opt.Adaptive,opt.ServerHash,opt.Down);
                        else other!.Transfer(destination,entry.Path,false,opt.Verify,st,cts.Token,opt.ServerHash);
                    }).GetAwaiter().GetResult();
                    if(entry.Size>=0&&new FileInfo(destination).Length!=entry.Size){File.Delete(destination);throw new IOException(I18n.T("遠端檔案大小已改變。"));}
                    while(st.Events.TryDequeue(out var warning))ShellLog(warning,"warn");
                    ShellLog(I18n.T("Virtual FileContents：暫存完成，交由 Explorer IStream 讀取。") ,"ok");
                    return destination;
                    } finally {shellUiEvents.Enqueue(()=>EndShellStats(st));}
                    }
                }
                Func<int,IntPtr>? openStream=null;
                if(streamDirect){
                    var session=new StreamingExport(entries,e=>s!=null?StreamingExport.OpenSftp(s,e):((SmbRemote)other!).OpenStreaming(e),s!=null?opt.Down:1,opt.Chunk,cts.Token,
                        (st,index)=>{ShellLog(I18n.F("串流拖出：{0}",entries[index].Name));shellUiEvents.Enqueue(()=>BeginShellStats(st,index+1,entries.Length,entries[index].Name));},
                        st=>shellUiEvents.Enqueue(()=>EndShellStats(st)),s!=null&&opt.Adaptive);
                    streaming=session;
                    Log(I18n.F("直接串流拖出已啟用；資料緩衝區上限 {0} MiB。",session.Capacity/1048576));
                    Log(I18n.T("直接串流的目的檔案及來源安全標記由接收端處理；原檔保留。"),"warn");
                    openStream=index=>{
                        if(preflightError!=null)throw preflightError;
                        cts.Token.ThrowIfCancellationRequested();var entry=entries[index];
                        if(entry.Size==0)session.ValidateEmpty(index);
                        return Marshal.GetComInterfaceForObject(new ShellReadStream(session,index,entry.Name,entry.Size,virtualData!,msg=>ShellLog(I18n.F("串流拖出失敗：{0}",msg),"error")),typeof(IShellReadStream));
                    };
                }else Log(I18n.T("使用磁碟暫存拖出（驗證、協定相容性或進階設定）。"));
                var data=new VirtualFileDrop(entries.Select(x=>new VirtualFileDrop.Item(x.Name,x.Size)).ToArray(),Materialize,()=>source.Released,msg=>ShellLog(msg,"error"),msg=>ShellLog(msg),openStream);
                virtualData=data;
                Marshal.ThrowExceptionForHR(data.SetAsyncMode(true));
                Log(I18n.F("原生 Virtual File 拖曳：{0} 個檔案。", entries.Length));
                try { effect=source.Run(data); }
                finally
                {
                    data.InOperation(out bool asyncActive);
                    Log($"OLE Async：Started={data.AsyncStarted}，InOperation={asyncActive}。" );
                    Log(I18n.F("OLE 診斷：HRESULT=0x{0:X8}，Effect=0x{1:X8}，描述請求={2}，內容請求={3}，放開前內容請求={4}，IStream 成功={5}。", source.LastHResult, source.LastEffect, data.DescriptorRequests, data.ContentRequests, data.EarlyContentRequests, data.StreamsProvided));
                }
            }
            else
            {
                string[] paths=side=="remote"?preparedFiles.ToArray():entries.Select(x=>x.Path).ToArray();
                if(paths.Length==0||paths.Any(p=>!Path.IsPathFullyQualified(p)||!File.Exists(p)))throw new IOException(I18n.T("檔案已不存在或尚未準備完成。"));
                var data=new DataObject();data.SetData(DataFormats.FileDrop,false,paths);
                try{effect=(uint)control.DoDragDrop(data,DragDropEffects.Copy);}
                finally{if(side=="remote"&&usePrepared)ReleasePrepared(advertised:true);}
            }
            Log(effect==1?I18n.T("OLE 目標接受複製；外部目標的最終寫入由目標程式處理。"):I18n.T("OLE 拖曳已取消或未被接受；原檔保留。"));
            accepted=effect==1;
        }
        finally
        {
            virtualData?.FinishDrag();
            nativeExportInProgress=false;activeNativeSide=null;activeNativeEntries=[];
            if(virtualData!=null){
                shellOperation=virtualData;shellStreaming=streaming;shellFolder=virtualFolder;shellCancellation=dragCancellation;cancellation=dragCancellation;
                SetBusy(true);PollShellExport();
                if(shellOperation!=null)Log(I18n.T("OLE 已交接；等待非同步擷取結束，可開啟傳輸狀態視窗。") );
            }else {if(streaming!=null)_=Task.Run(streaming.Dispose);dragCancellation?.Dispose();if(virtualFolder?.Invoke() is {} unused)Cache.Release(unused);RefreshCache(true);}
            UpdateExportControls();
            var pending=pendingNativeDrop;pendingNativeDrop=null;
            // Publish queued COM logs only once the OLE call and callback have unwound.
            BeginInvoke(new Action(FlushLogs));
            if(accepted && pending is {} job)BeginInvoke(new Action(async ()=>{try{if(!busy&&Connected)await TransferJobs(job.Jobs,job.Up,currentOptions,job.Move);}catch(Exception ex){Log(ex.Message,"error");}}));
        }
    }
}
