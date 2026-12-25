using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MsSftp;

internal sealed partial class MainForm : GlassForm
{
    const string Origin = "https://ms-sftp.local/";
    readonly WebView2 view = new() { Dock = DockStyle.Fill, TabIndex = 0 };
    bool autoFitConsole=true, resizingConsole;
    int consoleResizeStartHeight, consoleContentHeight;
    readonly Dictionary<string, (Form Form, WebView2 View)> windows = new();
    readonly HashSet<string> readyWindows = new();
    readonly Dictionary<string, string> snapshots = new();
    readonly Dictionary<string,Label> dropStrips = new();
    readonly List<string> logs = new();
    // OLE GetData can arrive on a COM callback thread. Never touch WebView2 there.
    readonly int uiThreadId = Environment.CurrentManagedThreadId;
    readonly ConcurrentQueue<(string Time, string Message, string Level)> pendingLogs = new();
    bool drainingLogs;
    CoreWebView2Environment? environment;
    readonly string dragToken = Guid.NewGuid().ToString("N");
    Options currentOptions = new(8,8,16,false,true,false);
    string draftProtocol="sftp";
    internal sealed record AdvancedDraft(string SecondaryHost="",int SecondaryPort=22,string ProxyKind="direct",
        string ProxyHost="",int ProxyPort=1080,string ProxyUser="",string ProxyPassword="");
    AdvancedDraft advanced=new();
    Guid? selectedLoginId;
    RemoteConnection? alternate;
    bool Connected => settings != null || alternate != null;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MS-SFTP");
    readonly NetworkAdapterManager networkAdapter;
    Dictionary<string, string> pins = new(StringComparer.OrdinalIgnoreCase);
    ServerSettings? settings;
    string localDir = "", remoteDir = "";
    List<Entry> locals = [], remotes = [];
    bool busy, closing, directUrlActive;
    readonly CancellationScope cancellationScope=new();
    CancellationTokenSource? cancellation { get=>cancellationScope.Source; set=>cancellationScope.Set(value); }
    readonly WindowSnapManager windowSnap;
    TransferState? transfer;
    long[] previous = [];
    readonly long[] previousPath=new long[2];
    string[] lastStates = [];
    long lastTick;
    string lastPhase = "";
    internal record Entry(string Name, string Path, bool Directory, long Size, bool Regular = true, DateTimeOffset? Modified = null);
    internal sealed record Options(int Up, int Down, int Chunk, bool Verify, bool Adaptive, bool ServerHash, bool Resume=false,bool Pack=false,bool AutoHash=false);
    internal record Job(string Local, string Remote, bool Directory=false, bool FolderBatch=false, IReadOnlyList<FolderTransfer.Item>? Packed=null,long Size=-1,bool Overwrite=false);

    public MainForm()
    {
        networkAdapter=new NetworkAdapterManager(dataDir);
        I18n.Load(dataDir);
        windowSnap=new WindowSnapManager(()=>nativeExportInProgress||closing,
            f=>{if(ReferenceEquals(f,this))autoFitConsole=false;});
        windowSnap.Attach(this);
        Text = "MS SFTP · Multi-Stream SFTP Client v1.8.1.0";
        Icon = AppIcon;
        Width = 940; Height = 285; MinimumSize = new Size(530, 220); StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(view);ActiveControl=view;
        ResizeBegin+=(_,_)=>{resizingConsole=true;consoleResizeStartHeight=Height;};
        ResizeEnd+=(_,_)=>{resizingConsole=false;if(Height!=consoleResizeStartHeight)autoFitConsole=false;FitConsole();};
        Shown += async (_, _) => await Initialize();
        InitializeTray();
        timer.Tick += (_, _) => { if (!nativeExportInProgress) { PollTrayExit(); if(!closing){FlushLogs(); TickStats(); RefreshCache(); PollTheme();} } };
        FormClosing += MainClosing;
        FormClosed += (_, _) => DisposeTray();
        Disposed += (_, _) => {DisposeTray();timer.Dispose();};
    }
    // CSS reports intrinsic content height, never viewport height. Only the
    // connection console may request this bounded, cosmetic resize.
    void FitConsole()
    {
        if(!autoFitConsole||resizingConsole||closing||IsDisposed||WindowState!=FormWindowState.Normal||consoleContentHeight<=0||view.Height<=0||view.CoreWebView2==null)return;
        var work=Screen.FromControl(this).WorkingArea;
        double pixels=consoleContentHeight*view.ZoomFactor*view.DeviceDpi/96.0;
        int frame=Math.Max(0,Height-view.Height);
        int max=Math.Max(MinimumSize.Height,work.Height);
        int target=(int)Math.Clamp(Math.Ceiling(pixels)+frame+2,MinimumSize.Height,max);
        if(Math.Abs(Height-target)<=2)return;
        int y=Math.Max(work.Top,Math.Min(Top,work.Bottom-target));
        SetBounds(Left,y,Width,target,BoundsSpecified.Y|BoundsSpecified.Height);
    }
    async Task Initialize()
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            TransferBudget.Load(dataDir);
            try{var saved=UserSettingsStore.Load(dataDir);advanced=saved.Advanced;currentOptions=saved.Options;selectedLoginId=saved.LastId;lastDownloadDirectory=saved.LastDownloadDirectory;lastUploadDirectory=saved.LastUploadDirectory;}
            catch(Exception ex){EnqueueLog(I18n.T("無法讀取儲存的登入資料：")+ex.Message,"error");}
            // Run before any drag sessions can start. Other running instances hold leases.
            try { int removed=await Task.Run(()=>{Cache.EnsureRoot();return Cache.Sweep(TransferBudget.CacheTtl);});
                if(removed>0)EnqueueLog(I18n.F("已清理 {0} 個過期拖曳暫存工作階段。",removed),"info"); }
            catch(Exception ex){EnqueueLog(I18n.T("暫存清理失敗：")+ex.Message,"warn");}
            var pinFile = Path.Combine(dataDir, "known-hosts.json");
            if (File.Exists(pinFile)) pins = new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(pinFile)) ?? new(), StringComparer.OrdinalIgnoreCase);
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dataDir, "WebView2"));
            EnqueueLog(I18n.F("執行環境：WebView2 {0} · .NET {1}",environment.BrowserVersionString,System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription),"info");
            await InitView(view, "connection");
            RefreshCache(true);
        }
        catch (Exception ex) { if(!exitRequested&&!closing)MessageBox.Show(this, I18n.T("無法初始化 WebView2 或信任資料：\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { initializing=false;if(!closing)timer.Start(); }
    }
    string Page(string id) => Origin + "index.html?window=" + id;
    async Task InitView(WebView2 web, string id)
    {
        web.DefaultBackgroundColor=AppTheme.Shell;
        await web.EnsureCoreWebView2Async(environment);
        var core=web.CoreWebView2;
        ApplyWebTheme(web);
        EmbeddedWeb.Install(core,Page(id),id=="preview"?PreviewResource:null);
        core.Settings.AreDevToolsEnabled=false; core.Settings.AreHostObjectsAllowed=false; core.Settings.AreDefaultScriptDialogsEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false; core.Settings.IsGeneralAutofillEnabled=false;
        core.NavigationStarting += (_,e)=> { if(e.Uri!=Page(id)) e.Cancel=true; };
        core.NewWindowRequested += (_,e)=>e.Handled=true; core.DownloadStarting += (_,e)=>e.Cancel=true;
        core.PermissionRequested += (_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += (_,e)=>Receive(id,e);
        if(id=="preview"){core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.IsZoomControlEnabled=false;core.IsMuted=true;}
        web.AllowExternalDrop=id!="preview"; core.Navigate(Page(id));
    }
    void To(string id,string payload)
    {
        var web=id=="connection"?view:windows.GetValueOrDefault(id).View;
        if(readyWindows.Contains(id)&&web is { IsDisposed:false }) web.CoreWebView2.PostWebMessageAsJson(payload);
    }
    string Pack(string type,object data)=>JsonSerializer.Serialize(new {type,data},json);
    void Send(string type, object data)
    {
        string payload=Pack(type,data);
        if(type=="job") snapshots.Remove("stats");
        if(type is "state" or "job" or "stats" or "protocol" or "windows" or "cache") snapshots[type]=payload;
        if(type=="log") { logs.Add(payload); if(logs.Count>5000) logs.RemoveAt(0); }
        foreach(var id in readyWindows.ToArray()) if(CanReceive(id,type)) To(id,payload);
    }
    static bool CanReceive(string id,string type)=>id=="preview"?type is "language" or "theme":type switch {
        "log"=>id=="logs", "job" or "stats"=>id=="transfer",
        "cache" or "windows" or "clearPassword" or "profiles" or "newProfile" or "profile" or "forgot" or "keySelected"=>id=="connection",
        "advanced" or "advancedStatus" or "networkDiagnostics" or "networkAdapterStatus"=>id=="advanced", "urlOptions" or "urlProxy" or "urlNotice" or "urlAccepted"=>id=="url", "clearSavedLogin"=>id=="connection", _=>true
    };
    int queuedLogs,droppedLogs;
    void EnqueueLog(string message,string level)
    {
        if(Interlocked.Increment(ref queuedLogs)>10000){Interlocked.Decrement(ref queuedLogs);Interlocked.Increment(ref droppedLogs);return;}
        message=SecurityHardening.Visible(message);
        if(message.Length>2048)message=message[..2048]+"…";
        pendingLogs.Enqueue((DateTime.Now.ToString("HH:mm:ss"),message,level));
    }
    void Log(string message,string level="info")
    {
        EnqueueLog(message,level);
        // Short-circuit: a non-UI callback must not read or operate on UI state.
        if(Environment.CurrentManagedThreadId==uiThreadId && !nativeExportInProgress) FlushLogs();
    }
    void FlushLogs()
    {
        // Also defer logs while OLE owns the nested message loop, even on the UI thread.
        // No synchronous Control.Invoke: the STA may be waiting for GetData to return.
        if(Environment.CurrentManagedThreadId!=uiThreadId || nativeExportInProgress || drainingLogs || closing) return;
        drainingLogs=true;
        try
        {
            int dropped=Interlocked.Exchange(ref droppedLogs,0);
            if(dropped>0)Send("log",new {time=DateTime.Now.ToString("HH:mm:ss"),message=I18n.F("狀態記錄已略過 {0} 筆訊息。",dropped),level="warn",label=I18n.T("WARN")});
            for(int i=0;i<500&&pendingLogs.TryDequeue(out var item);i++)
            {
                Interlocked.Decrement(ref queuedLogs);
                Send("log",new {time=item.Time,message=item.Message,level=item.Level,label=I18n.T(item.Level.ToUpperInvariant())});
                if(item.Level=="error") To("connection",Pack("notice",new {message=item.Message}));
            }
        }
        finally {drainingLogs=false;}
    }
    void State(){Send("state",new {busy,connected=Connected,cancellable=cancellation!=null&&!cancellation.IsCancellationRequested,cancelId=cancellationScope.Id,directUrlActive,networkProbeAvailable=SourceAddressPool.Targets(settings).Length>0,networkAdapterActive=networkAdapter.ActiveLease!=null,networkAdapterNoExternal,networkAdapterBlockedSwitch,networkAdapterBlockedMessage,networkAdapterStale=networkAdapter.StaleLeases().Length,networkAdapterOwnedElsewhere=networkAdapter.ForeignActiveLeases().Length>0,protocol=alternate?.Protocol??(settings!=null?"sftp":draftProtocol)}); UpdateExportControls();}
    void PublishWindows()=>Send("windows",windows.ToDictionary(x=>x.Key,x=>x.Value.Form.Visible));
    async Task Toggle(string id,bool showOnly=false)
    {
        if(exitRequested||id is not ("local" or "remote" or "transfer" or "logs" or "advanced" or "url" or "preview")||(id=="url"&&busy&&!directUrlActive)) return;
        if(windows.TryGetValue(id,out var existing)) { if(existing.Form.Visible&&!showOnly) existing.Form.Hide(); else {existing.Form.Show(); if(existing.Form.WindowState==FormWindowState.Minimized) existing.Form.WindowState=FormWindowState.Normal; existing.Form.Activate();if(id=="advanced"){PublishAdvanced();State();}if(id=="url"&&!directUrlActive)PublishUrlOptions();if(id=="preview")PublishPreview();} PublishWindows(); return; }
        var title=id switch {"local"=>I18n.T("本機 Local"),"remote"=>I18n.T("遠端 Remote"),"transfer"=>I18n.T("傳輸狀態 Transfer"),"advanced"=>I18n.T("進階設定"),"url"=>I18n.T("從 URL 下載"),"preview"=>I18n.T("快速預覽"),_=>I18n.T("狀態記錄 Session Log")};
        var f=new GlassForm {Text="MS SFTP · "+title, Width=id=="preview"?840:id=="logs"?750:650, Height=id=="preview"?620:id=="logs"?350:id=="url"?365:500,MinimumSize=new Size(330,220),StartPosition=FormStartPosition.WindowsDefaultLocation,ShowInTaskbar=true};
        f.Icon=AppIcon;windowSnap.Attach(f);
        var web=new WebView2 {Dock=DockStyle.Fill,TabIndex=0,DefaultBackgroundColor=AppTheme.Shell}; f.Controls.Add(web); f.ActiveControl=web;
        // An actual WinForms OLE drop target, independent of the WebView2 renderer.
        if(id is "local" or "remote") AddNativeDropTarget(f,id);
        if(id is "local" or "remote") AddExportBar(f,id);
        windows[id]=(f,web); UpdateExportControls();
        f.FormClosing+=(_,e)=>{if(!closing&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;restoreWindows.Remove(id);if(id=="preview")ClosePreview(true);else{f.Hide();PublishWindows();}}};
        pendingWindowInitializations++;
        try { f.Show(); PublishWindows();await InitView(web,id); } catch {readyWindows.Remove(id);windows.Remove(id);f.Dispose();PublishWindows();throw;}
        finally {pendingWindowInitializations--;}
    }
    void AddNativeDropTarget(Form form,string side)
    {
        var strip=new Label { Dock=DockStyle.Bottom, Height=38, TextAlign=ContentAlignment.MiddleCenter,
            BackColor=AppTheme.Strip, ForeColor=AppTheme.Ink,
            Text=side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"), AllowDrop=true };
        form.Controls.Add(strip); strip.SendToBack(); dropStrips[side]=strip;
        void Preview(DragEventArgs e)
        {
            bool allowed=(e.AllowedEffect&DragDropEffects.Copy)!=0 && (CanInternalNativeDrop(side) ||
                (!nativeExportInProgress && side=="remote" && Connected&&!busy&&e.Data?.GetDataPresent(DataFormats.FileDrop)==true));
            // Never ask Explorer to delete its files. The backend owns all deletion.
            e.Effect=allowed?DragDropEffects.Copy:DragDropEffects.None;
            strip.BackColor=allowed?AppTheme.DropSurface:AppTheme.Strip;
            strip.ForeColor=allowed&&AppTheme.Current.HighContrast?SystemColors.HighlightText:AppTheme.Ink;
            strip.Text=allowed?((e.KeyState&4)!=0?I18n.T("放開以確認安全移動或複製"):I18n.T("放開以複製")):(side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"));
        }
        strip.DragEnter+=(_,e)=>Preview(e); strip.DragOver+=(_,e)=>Preview(e);
        void Reset(){strip.BackColor=AppTheme.Strip;strip.ForeColor=AppTheme.Ink;strip.Text=(side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"));}
        strip.DragLeave+=(_,_)=>Reset();
        strip.DragDrop+=(_,e)=>{
            Preview(e); Reset(); if(e.Effect!=DragDropEffects.Copy)return;
            bool move=(e.KeyState&4)!=0;
            if(CanInternalNativeDrop(side)){try{AcceptInternalNativeDrop(side,move);}catch(Exception ex){e.Effect=DragDropEffects.None;Log(ex.Message,"error");}return;}
            if(e.Data?.GetData(DataFormats.FileDrop) is not string[] paths)return;
            // Let the shell finish its COPY drop before touching the source files.
            BeginInvoke(new Action(async ()=>{try{await ExternalDrop(paths,move);}catch(Exception ex){Log(ex.Message,"error");}}));
        };
    }
    static bool WantsMove(JsonElement e)=>e.TryGetProperty("move",out var m)&&m.ValueKind==JsonValueKind.True;
    async Task ExternalDrop(IEnumerable<string> paths,bool move)
    {
        if(exitRequested||!Connected||busy)throw new IOException(I18n.T("請先連線，並等待目前任務完成。"));
        var files=paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(4097).ToList();
        if(files.Count>4096)throw new IOException(I18n.T("選取檔案數超過安全限制。"));
        if(files.Count==0||files.Any(p=>!Path.IsPathFullyQualified(p)||IsExportCachePath(p)))throw new IOException(I18n.T("不安全的拖放來源。"));
        var entries=files.Select(p=>{p=Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));var attr=File.GetAttributes(p);bool dir=(attr&FileAttributes.Directory)!=0;FolderTransfer.CheckLocal(p,dir);if(!SafeWindowsName(Path.GetFileName(p)))throw new IOException(I18n.T("不安全的拖放來源。"));return new Entry(Path.GetFileName(p),p,dir,dir?0:new FileInfo(p).Length);}).ToList();
        if(entries.Any(x=>x.Directory)){
            var parents=entries.Select(x=>Path.GetDirectoryName(x.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(parents.Count!=1)throw new IOException(I18n.T("請分批拖入不同來源目錄。"));
            await TransferFolders(entries,true,move,parents[0]);
        }else await TransferJobs(entries.Select(p=>MakeJob(p,true)).ToList(),true,currentOptions,move);
    }
    void Replay(string id)
    {
        To(id,Pack("language",I18n.Payload()));
        To(id,Pack("theme",AppTheme.Payload()));
        if(id=="preview"){PublishPreview();return;}
        To(id,Pack("init",new {dragToken=(id is "local" or "remote")?dragToken:"",options=currentOptions}));
        foreach(var (type,value) in snapshots) if(CanReceive(id,type))To(id,value);
        if(id is "local" or "remote"){bool local=id=="local";To(id,PackPane(local));}
        if(id=="logs") foreach(var line in logs) To(id,line);
        if(id=="connection") RestoreLogin(true);
        if(id=="advanced"){PublishAdvanced();State();}
        if(id=="url")PublishUrlOptions();
    }
    void PublishAdvanced()
    {
        To("advanced",Pack("advanced",new {
            advanced.SecondaryHost,advanced.SecondaryPort,advanced.ProxyKind,advanced.ProxyHost,
            advanced.ProxyPort,advanced.ProxyUser,hasProxyPassword=advanced.ProxyPassword.Length>0,options=currentOptions
        }));
    }
    void PublishProfiles(UserSettings data)
    {
        // Do not serialize the credential-bearing records into WebView.
        To("connection",Pack("profiles",new {selectedId=selectedLoginId?.ToString("D")??"",
            items=data.Profiles.Select(p=>new {id=p.Id.ToString("D"),p.Profile.Protocol,p.Profile.Host,p.Profile.Port,p.Profile.User,p.Profile.Root})}));
    }
    LoginProfile WithCurrentRoute(LoginProfile profile)
    {
        string protocol=profile.Protocol;
        var proxy=protocol=="smb"||advanced.ProxyKind=="direct"?null:ProxySettings.Create(protocol,advanced.ProxyKind,advanced.ProxyHost,advanced.ProxyPort,advanced.ProxyUser,advanced.ProxyPassword);
        return profile with {Proxy=proxy,SecondaryHost=protocol=="sftp"?advanced.SecondaryHost:"",
            SecondaryPort=protocol=="sftp"?advanced.SecondaryPort:22};
    }
    void PublishLogin(SavedLogin saved)
    {
        var profile=saved.Profile;
        bool reusable=false;
        try{reusable=UserSettingsStore.SameLoginRoute(profile,WithCurrentRoute(profile));}catch(ArgumentException){}
        draftProtocol=profile.Protocol;State();PublishAdvanced();
        To("connection",Pack("profile",new {id=saved.Id.ToString("D"),profile.Protocol,profile.Host,profile.Port,profile.User,profile.Root,
            profile.KeyPath,hasSavedPassword=reusable,routeChanged=!reusable}));
    }
    void RestoreLogin(bool initialize=false)
    {
        try{
            var data=UserSettingsStore.Load(dataDir);
            if(initialize)selectedLoginId=data.LastId;
            var found=data.Profiles.FirstOrDefault(p=>p.Id==selectedLoginId);
            if(found==null)selectedLoginId=null;
            PublishProfiles(data);
            if(found!=null)PublishLogin(found);
        }catch(Exception ex){Log(I18n.T("無法讀取儲存的登入資料：")+ex.Message,"error");}
    }
    void SelectLogin(JsonElement e)
    {
        string id=Str(e,"profileId");
        Guid? wanted=id==""?null:Guid.TryParseExact(id,"D",out var g)?g:throw new ArgumentException("Invalid profile ID.");
        var data=UserSettingsStore.Select(dataDir,wanted);
        selectedLoginId=wanted;
        PublishProfiles(data);
        if(wanted.HasValue)PublishLogin(data.Profiles.Single(p=>p.Id==wanted));
        else {draftProtocol="sftp";State();PublishAdvanced();To("connection",Pack("newProfile",new{}));}
    }
    void ForgetLogin(JsonElement e)
    {
        if(!Guid.TryParseExact(Str(e,"profileId"),"D",out var id))return;
        var saved=UserSettingsStore.Load(dataDir).Profiles.FirstOrDefault(p=>p.Id==id);
        if(saved==null)return;
        if(MessageBox.Show(this,I18n.F("刪除儲存的連線 {0}？",SecurityHardening.Visible(saved.Profile.User+"@"+saved.Profile.Host+":"+saved.Profile.Port)),
            I18n.T("刪除所選連線"),MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var data=UserSettingsStore.Remove(dataDir,id);
        if(selectedLoginId==id)selectedLoginId=null;
        PublishProfiles(data);To("connection",Pack("forgot",new{}));
        Log(I18n.T("已移除儲存的登入資料。"));
    }
    void ApplyAdvanced(JsonElement e)
    {
        var options=ReadOptions(e);
        if(options.AutoHash&&(!options.Verify||!options.ServerHash))throw new ArgumentException("Invalid verification strategy.");
        var next=advanced;
        if(!Connected){
            if(draftProtocol=="sftp"){
                string secondary=Str(e,"secondaryHost").Trim();
                if(secondary.Length>0&&(secondary.Length>253||Uri.CheckHostName(secondary)==UriHostNameType.Unknown))
                    throw new ArgumentException(I18n.T("輔助 SFTP 主機不合法。"));
                next=next with {SecondaryHost=secondary,SecondaryPort=ReadSecondaryPort(e,secondary)};
            }
            if(draftProtocol!="smb"){
                string kind=Str(e,"proxyKind"),host=Str(e,"proxyHost").Trim(),user=Str(e,"proxyUser");
                int port=kind=="direct"?1080:Int(e,"proxyPort",1,65535);
                string password=Str(e,"proxyPassword");
                bool same=kind==advanced.ProxyKind && string.Equals(host,advanced.ProxyHost,StringComparison.OrdinalIgnoreCase)
                    && port==advanced.ProxyPort && user==advanced.ProxyUser;
                if(password.Length==0 && same && e.GetProperty("keepProxyPassword").GetBoolean())password=advanced.ProxyPassword;
                var proxy=ProxySettings.Create(draftProtocol,kind,host,port,user,password);
                next=next with {ProxyKind=proxy?.Kind??"direct",ProxyHost=proxy?.Host??"",ProxyPort=port,
                    ProxyUser=proxy?.User??"",ProxyPassword=proxy?.Password??""};
            }
        }
        // Commit settings before changing runtime state, and never couple them
        // to a login profile or the "remember login" checkbox.
        UserSettingsStore.SaveAdvanced(dataDir,next,options);
        if(next.SecondaryHost!=advanced.SecondaryHost||(next.SecondaryHost.Length>0&&next.SecondaryPort!=advanced.SecondaryPort)||
            next.ProxyKind!=advanced.ProxyKind||next.ProxyHost!=advanced.ProxyHost||
            (next.ProxyKind!="direct"&&next.ProxyPort!=advanced.ProxyPort)||next.ProxyUser!=advanced.ProxyUser)
            To("connection",Pack("clearSavedLogin",new{}));
        advanced=next;
        currentOptions=options;
        PublishAdvanced();
        To("url",Pack("urlProxy",new {hasProxy=advanced.ProxyKind!="direct"}));
        To("advanced",Pack("advancedStatus",new {message=I18n.T("已套用並儲存")}));
    }
    void SetBusy(bool value) { busy = value; State(); RefreshTrayStatus(); }
    static string Str(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    static int Int(JsonElement e, string name, int min, int max) { var n = e.GetProperty(name).GetInt32(); if (n < min || n > max) throw new ArgumentException($"{name}: {min}–{max}"); return n; }
    internal static int ReadSecondaryPort(JsonElement e,string host)
    {
        if(string.IsNullOrWhiteSpace(host))return 22;
        if(!e.TryGetProperty("secondaryPort",out var value)||value.ValueKind==JsonValueKind.Null)return 22;
        return Int(e,"secondaryPort",1,65535);
    }
    static Options ReadOptions(JsonElement e) => new(Int(e,"up",1,64), Int(e,"down",1,64), Int(e,"chunk",1,256), e.GetProperty("verify").GetBoolean(),e.TryGetProperty("adaptive",out var a)&&a.GetBoolean(),e.TryGetProperty("serverHash",out var h)&&h.GetBoolean(),e.TryGetProperty("resume",out var r)&&r.GetBoolean(),e.TryGetProperty("pack",out var p)&&p.GetBoolean(),e.TryGetProperty("autoHash",out var ah)&&ah.GetBoolean());
    internal static bool AllowedAction(string id,string action)=>action=="ready"||(id switch {
        "connection"=>action is "connect" or "chooseKey" or "disconnect" or "language" or "toggle" or "draftProtocol" or "selectProfile" or "forget" or "layout" or "downloadUrl" or "theme",
        "advanced"=>action is "advancedApply" or "advancedReset" or "networkDiscover" or "networkProbe" or "networkAdapterStart" or "networkAdapterStop" or "networkAdapterCleanup",
        "url"=>action is "directDownload" or "cancel",
        "local"=>action is "manage" or "local" or "selection" or "nativeDrag" or "upload" or "download" or "preview",
        "remote"=>action is "manage" or "remote" or "selection" or "nativeDrag" or "upload" or "download" or "pickUpload" or "saveDownload" or "externalDrop" or "dropError" or "preview",
        "preview"=>action is "closePreview" or "mediaReady" or "mediaRejected",
        "transfer"=>action is "cancel" or "resetConnections" or "skipVerification", _=>false
    });
    async void Receive(string id, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closing||args.Source != Page(id)) return;
        try
        {
            string raw=args.WebMessageAsJson;
            if(raw.Length>2*1024*1024)throw new IOException(I18n.T("介面訊息超過安全限制。"));
            using var doc = JsonDocument.Parse(raw);
            var e = doc.RootElement;
            var action = Str(e,"action");
            if(!AllowedAction(id,action)){Log(I18n.F("已拒絕未授權的介面操作：{0}",id),"warn");return;}
            if(e.TryGetProperty("paths",out var requested)&& (requested.ValueKind!=JsonValueKind.Array||requested.GetArrayLength()>4096))throw new IOException(I18n.T("選取檔案數超過安全限制。"));
            if(action=="ready") { if(!readyWindows.Add(id)) return; if(id=="connection") {Log(I18n.T("MS SFTP v1.8.1.0 已啟動")); State(); try{LoadLocal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));}catch(Exception ex){Log(ex.Message,"error");} PublishWindows();} Replay(id); return; }
            if(exitRequested)return;
            if(nativeExportInProgress){
                if(action=="externalDrop"&&id=="remote"&&activeNativeSide=="local")AcceptInternalNativeDrop(id,WantsMove(e));
                return;
            }
            if(action=="layout" && id=="connection") {
                if(readyWindows.Contains(id)&&e.TryGetProperty("height",out var h)&&h.ValueKind==JsonValueKind.Number&&h.TryGetInt32(out int height)&&height is >= 1 and <= 4096){consoleContentHeight=height;FitConsole();}
                return;
            }
            if(action=="theme" && id=="connection"){
                try{AppTheme.Set(dataDir,Str(e,"mode"));ApplyTheme();}
                catch(Exception){Log(I18n.T("無法儲存主題設定。"),"error");To(id,Pack("theme",AppTheme.Payload()));}
                return;
            }
            if(action=="language" && id=="connection") {
                if(busy) {To(id,Pack("language",I18n.Payload()));return;}
                try { I18n.Set(dataDir,Str(e,"locale")); }
                catch(Exception ex) { Log(I18n.T("無法儲存語言設定：")+ex.Message,"error");To(id,Pack("language",I18n.Payload()));return; }
                RefreshTrayStatus();RefreshCaptionLanguage();foreach(var (key,w) in windows){w.Form.Text="MS SFTP · "+I18n.T(key switch {"local"=>"本機 Local","remote"=>"遠端 Remote","transfer"=>"傳輸狀態 Transfer","advanced"=>"進階設定","url"=>"從 URL 下載","preview"=>"快速預覽",_=>"狀態記錄 Session Log"});if(w.Form is GlassForm shell)shell.RefreshCaptionLanguage();}
                foreach(var (key,label) in dropStrips) label.Text=I18n.T(key=="remote"?"原生拖放區 · 拖入上傳 / Shift 確認移動":"原生拖放區 · 拖入遠端檔案 / 保留來源");
                UpdateExportControls(); Send("language",I18n.Payload());Log(I18n.T("語言已變更。"));return;
            }
            if(action=="selection" && id is ("local" or "remote")){SetSelection(id,e);return;}
            if(action=="nativeDrag" && id is ("local" or "remote")){RequestRowDrag(id,e);return;}
            if(action=="closePreview"&&id=="preview"){ClosePreview(true);return;}
            if(action=="mediaReady"&&id=="preview"){MediaReady(e);return;}
            if(action=="mediaRejected"&&id=="preview"){MediaRejected(e);return;}
            if(action=="preview"&&id is ("local" or "remote")){await RequestPreview(id,e);return;}
            if(action=="toggle" && id=="connection") {string window=Str(e,"window");if(window!="preview")await Toggle(window);return;}
            if(action=="downloadUrl" && id=="connection"){if(!busy||directUrlActive)await Toggle("url");return;}
            if(action=="chooseKey" && id=="connection" && !busy && !Connected){
                using var picker=new OpenFileDialog{Title=I18n.T("選擇 SSH 私鑰"),CheckFileExists=true,Multiselect=false,RestoreDirectory=true};
                if(picker.ShowDialog(this)==DialogResult.OK)To(id,Pack("keySelected",new {path=picker.FileName}));
                return;
            }
            if(action=="draftProtocol" && id=="connection" && !busy && !Connected){
                string p=Str(e,"protocol");
                if(p is "sftp" or "smb" or "ftp" or "ftps" or "http" or "https"){draftProtocol=p;State();}
                return;
            }
            if(action=="selectProfile"&&id=="connection"&&!busy&&!Connected){SelectLogin(e);return;}
            if(action=="forget"&&id=="connection"&&!busy&&!Connected){ForgetLogin(e);return;}
            if(id=="transfer" && action is ("resetConnections" or "skipVerification")){
                if(transfer is {} current && cancellation is {IsCancellationRequested:false}
                    && e.TryGetProperty("controlId",out var controlId) && controlId.ValueKind==JsonValueKind.String){
                    string token=controlId.GetString()??"";
                    if(action=="resetConnections"&&current.TryRequestReset(token))
                        Log(I18n.T("已要求重建目前 SFTP 資料連線。"),"info");
                    if(action=="skipVerification"&&current.TryRequestSkip(token))
                        Log(I18n.T("已要求跳過 SHA-256 驗證。"),"warn");
                    TickStats();
                }
                return;
            }
            if (action == "cancel") {
                if(id=="url"&&!directUrlActive)return;
                if(e.TryGetProperty("cancelId",out var cancelId)&&cancelId.ValueKind==JsonValueKind.String&&cancellationScope.TryCancel(cancelId.GetString())){
                    State();Log(I18n.T("取消已要求，等待目前 I/O 結束。"),"warn");
                }
                return;
            }
            if(action=="dropError"&&id=="remote"){Log(I18n.T("WebView2 拖放失敗：")+Str(e,"message")+I18n.T("；可改拖至遠端窗口底部的原生拖放區。"),"warn");return;}
            if (busy) {if(action is "externalDrop" or "upload" or "download")Log(I18n.T("目前有傳輸任務，未接受拖放。"),"warn");return;}
            if(action is "networkDiscover" or "networkProbe"){await RefreshNetworkDiagnostics(action=="networkProbe");return;}
            if(action=="networkAdapterStart"){await StartTemporaryNetworkAdapter(Str(e,"switchName"));return;}
            if(action=="networkAdapterStop"){await StopTemporaryNetworkAdapter();return;}
            if(action=="networkAdapterCleanup"){await CleanupStaleNetworkAdapter();return;}
            if(action=="advancedReset" && id=="advanced"){PublishAdvanced();return;}
            if(action=="advancedApply" && id=="advanced"){ApplyAdvanced(e);return;}
            switch (action)
            {
                case "connect": if (!Connected && id=="connection") await ConnectServer(e); break;
                case "disconnect": remoteClipboard=null; ClearExportSelection("remote"); settings = null; alternate?.Dispose(); alternate=null; remotes.Clear(); remoteDir = ""; PublishPane(false); State(); RestoreLogin(); Log(I18n.T("已中斷連線")); break;
                case "manage": await ManageFiles(id,e); break;
                case "directDownload": await DownloadUrl(e); break;
                case "pickUpload": await PickRemoteUpload(); break;
                case "saveDownload": await SaveRemoteDownload(e); break;
                case "local": LoadLocal(Str(e,"path")); break;
                case "remote": await NavigateRemote(Str(e,"path")); break;
                case "upload": case "download":
                    if (!Connected) throw new InvalidOperationException(I18n.T("請先連線。"));
                    bool up = action == "upload";
                    bool hasToken=e.TryGetProperty("dragToken",out var token);
                    if((hasToken&&token.GetString()!=dragToken)||(!hasToken&&id!=(up?"local":"remote")))throw new IOException(I18n.T("無效拖放來源。"));
                    var list = up ? locals : remotes;
                    var entries = e.GetProperty("paths").EnumerateArray().Select(p => list.FirstOrDefault(x => x.Path == p.GetString()) ?? throw new IOException(I18n.T("檔案列表已變更，請重新選取。"))).Distinct().ToList();
                    if (entries.Count == 0 || entries.Any(x => x.Name==".." || (!x.Directory && !x.Regular))) throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));
                    bool move=WantsMove(e) && hasToken;
                    if(entries.Any(x=>x.Directory)) await TransferFolders(entries,up,move);
                    else await TransferJobs(entries.Select(x => MakeJob(x, up)).ToList(), up, currentOptions, move); break;
                case "externalDrop":
                    if(id!="remote")break;
                    var files = args.AdditionalObjects?.Select(f => f switch { CoreWebView2File file => file.Path, FileInfo info => info.FullName, _ => "" }).ToList() ?? [];
                    await ExternalDrop(files,WantsMove(e)); break;
            }
        }
        catch (Exception ex) { if(id=="advanced")To(id,Pack("advancedStatus",new {message=ex.Message})); Log(ex.Message,"error"); }
    }
    internal static void CheckPaneBudget(IReadOnlyList<Entry> entries)
    {
        long chars=0;
        if(entries.Count>20000)throw new IOException("File pane limit: 20,000 entries");
        foreach(var e in entries)
            if(e.Name.Length>1024||e.Path.Length>4096||(chars+=e.Name.Length+e.Path.Length)>1024*1024)
                throw new IOException("File pane text limit");
    }
    void PublishPane(bool local) { if(previewOpen)ClosePreview();To(local?"local":"remote",PackPane(local)); }
    string PackPane(bool local)
    {
        string side=local?"local":"remote";
        var payload=Pack("pane",new{side,path=local?localDir:remoteDir,entries=local?locals:remotes});
        if(System.Text.Encoding.UTF8.GetByteCount(payload)>12*1024*1024)throw new IOException("File pane JSON limit");
        return payload;
    }
    void LoadLocal(string path)
    {
        var dir = new DirectoryInfo(path);
        var entries = new List<Entry>();
        if (dir.Parent != null) entries.Add(new("..",dir.Parent.FullName,true,0));
        entries.AddRange(TransferBudget.BoundedList(dir.EnumerateFileSystemInfos()).OrderByDescending(x=>x is DirectoryInfo).ThenBy(x=>x.Name).Select(x=>new Entry(x.Name,x.FullName,x is DirectoryInfo,x is FileInfo f?f.Length:0,Modified:x.LastWriteTimeUtc)));
        CheckPaneBudget(entries); ClearExportSelection("local"); localDir = dir.FullName; locals = entries; PublishPane(true);
    }
    static (string Path, List<Entry> Entries) ReadRemote(ServerSettings s, string path)
    {
        using var c = s.Connect(); c.ChangeDirectory(path); string actual = c.WorkingDirectory;
        var entries = new List<Entry>();
        if (actual != "/") entries.Add(new("..",TransferEngine.JoinRemote(actual,".."),true,0));
        entries.AddRange(FolderTransfer.RemoteEntries(c,actual,CancellationToken.None).OrderByDescending(x=>x.IsDirectory).ThenBy(x=>x.Name).Select(x=>new Entry(x.Name,x.FullName,x.IsDirectory,x.Length,x.IsRegularFile,x.LastWriteTimeUtc)));
        return (actual,entries);
    }
    void SetRemote((string Path,List<Entry> Entries) r) { CheckPaneBudget(r.Entries); ClearExportSelection("remote"); remoteDir=r.Path; remotes=r.Entries; PublishPane(false); }
    void SavePin(string key,string fingerprint)
    {
        var updated = new Dictionary<string,string>(pins,StringComparer.OrdinalIgnoreCase) { [key] = fingerprint };
        string path = Path.Combine(dataDir,"known-hosts.json"), tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp,JsonSerializer.Serialize(updated,json)); File.Move(tmp,path,true); pins=updated; }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    async Task ConnectServer(JsonElement e)
    {
        string host=Str(e,"host").Trim(), user=Str(e,"user").Trim(); int port=Int(e,"port",1,65535);
        string protocol=Str(e,"protocol"), root=Str(e,"root").Trim(), password=Str(e,"password");
        string keyPath=e.TryGetProperty("keyPath",out var kp)?(kp.GetString()??"").Trim():"";
        bool keyMode=e.TryGetProperty("keyMode",out var km)&&km.ValueKind==JsonValueKind.True;
        if(keyMode&&(protocol!="sftp"||keyPath.Length==0||keyPath.Length>1024||keyPath.Any(char.IsControl)))
            throw new ArgumentException(I18n.T("請選擇本機 SSH 私鑰檔案。"));
        if(!keyMode)keyPath="";
        draftProtocol=protocol;
        string secondary=protocol=="sftp"?advanced.SecondaryHost:"";
        int secondaryPort=protocol=="sftp"?advanced.SecondaryPort:22;
        if(secondary.Length>0 && string.Equals(host,secondary,StringComparison.OrdinalIgnoreCase)&&port==secondaryPort)
            throw new ArgumentException(I18n.T("Duplicate SFTP endpoint"));
        bool remember=e.GetProperty("remember").GetBoolean();
        string kind=protocol=="smb"?"direct":advanced.ProxyKind;
        var proxy=kind=="direct"?null:ProxySettings.Create(protocol,kind,advanced.ProxyHost,advanced.ProxyPort,advanced.ProxyUser,advanced.ProxyPassword);
        bool useServer=e.TryGetProperty("useSavedPassword",out var use)&&use.ValueKind==JsonValueKind.True&&password.Length==0;
        if(useServer){
            var requested=new LoginProfile(protocol,host,port,user,"",root,proxy,secondary,secondaryPort,keyPath);
            if(!Guid.TryParseExact(Str(e,"profileId"),"D",out var savedId)||savedId!=selectedLoginId)
                throw new IOException(I18n.T("儲存的登入資料與目前連線不符，請重新輸入密碼。"));
            var saved=UserSettingsStore.Load(dataDir).Profiles.FirstOrDefault(p=>p.Id==savedId);
            if(saved==null||!UserSettingsStore.SameLoginRoute(saved.Profile,requested))
                throw new IOException(I18n.T("儲存的登入資料與目前連線不符，請重新輸入密碼。"));
            password=saved.Profile.Password;
        }
        var profile=new LoginProfile(protocol,host,port,user,password,root,proxy,secondary,secondaryPort,keyPath);
        if(proxy!=null)Log(I18n.F("使用 Proxy：{0} {1}:{2}",proxy.Kind,proxy.Host,proxy.Port));
        if(protocol!="sftp") { await ConnectAlternate(profile,remember);return; }
        if (host.Length==0 || user.Length==0) throw new ArgumentException(I18n.T("請填入 Host 和 User。"));
        string key=$"[{host.ToLowerInvariant()}]:{port}";
        var s = new ServerSettings(host,port,user,password,pins.GetValueOrDefault(key) ?? "",proxy,KeyPath:keyPath);
        SetBusy(true); Log(I18n.F("連線至 {0}:{1} …", host, port));
        try
        {
            (string Path,List<Entry> Entries) result;
            try { result=await Task.Run(()=>ReadRemote(s,".")); }
            catch (HostKeyException ex)
            {
                if (s.Fingerprint.Length!=0) throw new IOException(I18n.F("Host Key 已變更，拒絕連線。\n原指紋：{0}\n新指紋：{1}\n請先經可信管道核對，再手動管理 known-hosts.json。", s.Fingerprint, ex.Observed));
                if(exitRequested)return;
                var choice = MessageBox.Show(this,I18n.F("首次連線至 {0}:{1}\n\nSSH Host Key：\n{2}\n\n請先透過可信管道確認指紋。\n是：信任並儲存\n否：僅本次連線信任\n取消：拒絕連線", host, port, ex.Observed), I18n.T("主 SFTP 端點")+" · "+I18n.T("SSH Host Key 信任確認"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
                if (choice==DialogResult.Cancel) { Log(I18n.T("已拒絕未驗證的 Host Key。"),"warn"); return; }
                s=s with { Fingerprint=ex.Observed };
                result=await Task.Run(()=>ReadRemote(s,"."));
                if (choice==DialogResult.Yes) SavePin(key,s.Fingerprint);
                Log(choice==DialogResult.Yes ? I18n.T("已儲存 SSH Host Key。") : I18n.T("僅此次工作階段信任 SSH Host Key。"));
            }
            if(exitRequested)return;
            if(secondary.Length>0){
                string secondaryKey=$"[{secondary.ToLowerInvariant()}]:{secondaryPort}";
                var candidate=s with {Host=secondary,Port=secondaryPort,Fingerprint=pins.GetValueOrDefault(secondaryKey)??""};
                try {
                    await Task.Run(()=>{using var c=candidate.Connect();});
                }
                catch(HostKeyException ex) {
                    if(candidate.Fingerprint.Length!=0)
                        throw new IOException(I18n.F("Host Key 已變更，拒絕連線。\n原指紋：{0}\n新指紋：{1}\n請先經可信管道核對，再手動管理 known-hosts.json。",candidate.Fingerprint,ex.Observed));
                    if(exitRequested)return;
                    var choice=MessageBox.Show(this,I18n.F("首次連線至 {0}:{1}\n\nSSH Host Key：\n{2}\n\n請先透過可信管道確認指紋。\n是：信任並儲存\n否：僅本次連線信任\n取消：拒絕連線",secondary,secondaryPort,ex.Observed),
                        I18n.T("輔助 SFTP 端點")+" · "+I18n.T("SSH Host Key 信任確認"),MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button3);
                    if(choice==DialogResult.Cancel){Log(I18n.T("已拒絕未驗證的 Host Key。"),"warn");return;}
                    candidate=candidate with {Fingerprint=ex.Observed};
                    await Task.Run(()=>{using var c=candidate.Connect();});
                    if(choice==DialogResult.Yes)SavePin(secondaryKey,candidate.Fingerprint);
                    Log(I18n.T(choice==DialogResult.Yes?"已儲存 SSH Host Key。":"僅此次工作階段信任 SSH Host Key。"));
                }
                // Independent host keys authenticate each endpoint. Storage equivalence
                // remains a separate trust decision and is checked by transfer safeguards.
                if(exitRequested)return;
                if(MessageBox.Show(this,I18n.T("請確認兩個 SFTP 端點屬於同一個可信儲存後端，並使用相同帳密。相同 SSH 金鑰不足以證明儲存空間相同。"),"MS SFTP",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                s=s with {SecondaryHost=secondary,SecondaryPort=secondaryPort,SecondaryFingerprint=candidate.Fingerprint};
                Log(I18n.F("SFTP secondary endpoint: {0}",secondary+":"+secondaryPort));
            }
            CheckPaneBudget(result.Entries); settings=s; SetRemote(result); SaveLogin(profile,remember); Send("clearPassword",new {}); Log(I18n.F("已連線：{0}:{1} · {2}", host, port, s.Fingerprint),"ok");
        }
        finally { SetBusy(false); }
    }
    void SaveLogin(LoginProfile profile,bool remember)
    {
        try {
            // Unchecking remember must not erase another saved profile.
            if(remember)selectedLoginId=UserSettingsStore.SaveLogin(dataDir,profile).Id;
            else selectedLoginId=null;
            PublishProfiles(UserSettingsStore.Load(dataDir));
        }
        catch(Exception ex){Log(I18n.T("登入成功，但無法更新密碼儲存：")+ex.Message,"warn");}
    }
    async Task ConnectAlternate(LoginProfile p,bool remember)
    {
        if(p.Protocol is "ftp" or "http") if(MessageBox.Show(this,I18n.T("此協定不加密傳輸，帳密及檔案可能被讀取。仍要連線？"),I18n.T("未加密連線"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        SetBusy(true); RemoteConnection? candidate=null;
        try {candidate=await Task.Run(()=>RemoteConnection.Create(p));if(p.Protocol=="smb"){var security=await SmbSecurity.InspectAsync(p.Host.Trim(),p.Root.Trim('/','\\'));Log(security.Message,security.Protected?"info":"warn");if(!security.Protected)throw new IOException(security.Message);}var result=await Task.Run(()=>candidate.List("/"));CheckPaneBudget(result.Entries);alternate=candidate;candidate=null;SetRemote(result);SaveLogin(p,remember);Send("clearPassword",new{});Log(I18n.F("已連線：{0} · {1}", p.Protocol, p.Host),"ok");}
        finally {candidate?.Dispose();SetBusy(false);}
    }
    async Task NavigateRemote(string path)
    {
        if (!Connected) return;
        SetBusy(true);
        try { if (!path.StartsWith('/')) path=TransferEngine.JoinRemote(remoteDir,path); SetRemote(await Task.Run(()=>ReadCurrent(path))); }
        finally { SetBusy(false); }
    }
    (string Path,List<Entry> Entries) ReadCurrent(string path)=>settings is {} s?ReadRemote(s,path):alternate!.List(path);
    internal static bool SafeWindowsName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.EndsWith('.') || name.EndsWith(' ')) return false;
        var stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") && !(stem.Length==4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]));
    }
    Job MakeJob(Entry x,bool up)
    {
        if(!up)SecurityHardening.CheckDownloadName(x.Name);
        if (!up && !SafeWindowsName(x.Name)) throw new IOException(I18n.T("不安全的 Windows 檔名：")+x.Name);
        return new(up ? x.Path : Path.Combine(localDir,x.Name), up ? TransferEngine.JoinRemote(remoteDir,x.Name) : x.Path,Size:x.Size);
    }
    async Task TransferFolders(List<Entry> entries,bool up,bool move,string? sourceBase=null,string? localBaseOverride=null)
    {
        var s=settings;var other=alternate;if(s==null&&other==null)return;
        if(move&&MessageBox.Show(this,I18n.T("資料夾只支援複製，保留所有來源。繼續？"),I18n.T("安全移動確認"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        string lb=localBaseOverride??sourceBase??localDir,rb=remoteDir;
        if(up&&entries.Any(e=>IsExportCachePath(e.Path)))throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));
        List<FolderTransfer.Item> plan; bool packed=false;
        using(var scan=new CancellationTokenSource()){
            cancellation=scan;SetBusy(true);Log(I18n.T("正在掃描資料夾…"));
            try{scan.CancelAfter(TransferBudget.JobDeadline);plan=await Task.Run(()=>s!=null?FolderTransfer.Prepare(s,entries,lb,rb,up,scan.Token):FolderTransfer.Prepare(other!,entries,lb,rb,up,scan.Token));scan.Token.ThrowIfCancellationRequested();
                if(up&&plan.Any(x=>IsExportCachePath(x.Local)))throw new IOException(I18n.T("資料夾含有不安全的名稱、連結或特殊檔案，已停止。"));
                if(plan.Any(x=>x.Overwrite)){
                    string prompt=I18n.F("目的地已有 {0} 個同名資料夾及 {1} 個同名檔案。合併資料夾並覆寫這些檔案？其他目的地檔案與來源均會保留。",plan.Count(x=>x.Overwrite&&x.Directory),plan.Count(x=>x.Overwrite&&!x.Directory));
                    if(up&&s!=null&&plan.Any(x=>x.Overwrite&&!x.Directory))
                        prompt+="\n\n"+I18n.T("若 SFTP 伺服器不支援原子覆寫，將先暫存原檔，再提交新檔。目的名稱可能短暫不存在；確認成功後自動清理本次備份，失敗時保留。");
                    if(MessageBox.Show(this,prompt,I18n.T("合併並覆寫"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){Log(I18n.T("傳輸已取消。"),"warn");return;}
                    scan.Token.ThrowIfCancellationRequested();
                }
                if(!plan.Any(x=>x.Overwrite)&&currentOptions.Pack&&s!=null&&entries.Count==1&&entries[0].Directory)packed=await Task.Run(()=>(up?PackedTransfer.Eligible(plan):PackedTransfer.EligibleDownload(plan))&&PackedTransfer.Probe(s,rb,scan.Token));}
            catch(OperationCanceledException){Log(I18n.T("傳輸已取消。"),"warn");return;}
            finally{cancellation=null;SetBusy(false);}
        }
        Log(I18n.F("資料夾佇列：{0} 個資料夾、{1} 個檔案。",plan.Count(x=>x.Directory),plan.Count(x=>!x.Directory)));
        if(packed){Log(I18n.T("已選擇自動封裝傳輸。"));await TransferJobs([new Job(plan[0].Local,plan[0].Remote,false,true,plan)],up,currentOptions);}
        else await TransferJobs(plan.Select(x=>new Job(x.Local,x.Remote,x.Directory,true,Size:x.Size,Overwrite:x.Overwrite)).ToList(),up,currentOptions);
    }
    async Task<bool> TransferJobs(List<Job> jobs,bool up,Options opt,bool move=false,bool export=false)
    {
        if (exitRequested || !Connected || jobs.Count==0) return false;
        bool success=false;
        var s=settings; var other=alternate;
        // No protocol-independent safe remote deletion exists. Offer a non-destructive copy instead.
        using var cts=new CancellationTokenSource(); cancellation=cts; SetBusy(true);
        if(move){
            string prompt=up&&s!=null?I18n.F("只有在你信任 {0}:{1} 的儲存行為時才可移動。即使 SHA-256 一致，伺服器仍可能遺失資料。確定驗證後刪除本機來源？",s.Host,s.Port):I18n.T("此協定或方向暫停自動刪除來源。改為複製並保留原檔？");
            if(up&&s!=null)prompt+="\n\n"+I18n.F("涉及 {0} 個檔案：",jobs.Count)+"\n"+string.Join("\n",jobs.Take(5).Select(j=>j.Local+" → "+j.Remote))+(jobs.Count>5?"\n…":"");
            if(MessageBox.Show(this,prompt,I18n.T("安全移動確認"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){cancellation=null;SetBusy(false);return false;}
            if(!up||s==null){move=false;Log(I18n.T("已改為複製，來源保留。"),"warn");}else opt=opt with {Verify=true,ServerHash=opt.Verify&&opt.ServerHash,AutoHash=opt.Verify&&opt.ServerHash&&opt.AutoHash};
        }
        if(s?.Multi==true&&!opt.Verify){
            opt=opt with {Verify=true,ServerHash=false,AutoHash=false};
            Log(I18n.T("雙端點傳輸已自動啟用完整 SHA-256 驗證。"),"warn");
        }
        if(!jobs.Any(j=>j.FolderBatch))Log(I18n.F("{0} · {1}佇列：{2} 個檔案，{3} 條 worker / 每檔。", I18n.T(move?"移動（強制 SHA-256）":"複製"), I18n.T(up?"上傳":"下載"), jobs.Count, (s!=null?(up?opt.Up:opt.Down):1)));
        try
        {
            for (int i=0;i<jobs.Count;i++)
            {
                cts.Token.ThrowIfCancellationRequested(); var job=jobs[i];
                if((s!=null || other is DavRemote) && !move && !export && !job.Directory && job.Packed==null && job.Size>=0 && job.Size<=(long)opt.Chunk*1048576)
                {
                    int count=SmallBatchCount(jobs,i,jobs.Count-i,(long)opt.Chunk*1048576);
                    if(count>1){
                        await TransferSmallBatch(jobs.GetRange(i,count),i,jobs.Count,up,opt,s,other,cts);
                        i+=count-1;continue;
                    }
                }
                var st=new TransferState(job.Directory?1:s!=null?(up?opt.Up:opt.Down):1,up);
                st.AllowControls=s!=null&&!job.Directory&&job.Packed==null;st.AllowSkip=st.AllowControls&&s?.Multi==false&&!move&&!export&&!opt.Resume; transfer=st; previous=new long[st.Workers.Length]; Array.Clear(previousPath); lastStates=new string[st.Workers.Length]; lastTick=Stopwatch.GetTimestamp(); lastPhase="";
                Send("job",new { index=i+1,count=jobs.Count,name=Path.GetFileName(job.Local),up });
                Log($"[{i+1}/{jobs.Count}] {(up?"↑":"↓")} {job.Local} ↔ {job.Remote}");
                try
                {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    deadline.CancelAfter(TransferBudget.JobDeadline);
                    await Task.Run(async ()=>{
                        if(job.Packed is {} packedPlan){if(up)await PackedTransfer.Upload(s!,packedPlan,(long)opt.Chunk*1048576,opt.Adaptive,st,deadline.Token);else await PackedTransfer.Download(s!,packedPlan,(long)opt.Chunk*1048576,opt.Adaptive,st,deadline.Token);return;}
                        if(job.FolderBatch){
                            if(s!=null)FolderTransfer.CheckAndCreate(s,new(job.Local,job.Remote,job.Directory,Overwrite:job.Overwrite),up,deadline.Token);else FolderTransfer.CheckAndCreate(other!,new(job.Local,job.Remote,job.Directory,Overwrite:job.Overwrite),up,deadline.Token);
                            if(job.Directory){st.SetPhase(TransferPhase.Completed);return;}
                        }
                        using FileStream? sourceLock=move?SafeMove.OpenSource(job.Local):null;
                        if(s!=null) await TransferEngine.RunAsync(s,job.Local,job.Remote,up,(long)opt.Chunk*1048576,opt.Verify,st,deadline.Token,sourceLock,opt.Adaptive,opt.ServerHash,opt.Down,resumeDownload:opt.Resume&&!up&&!export&&!job.FolderBatch,autoHash:opt.AutoHash,chooseVerification:(error,retry)=>ChooseVerification(error,retry,deadline.Token),overwrite:job.Overwrite);
                        else other!.Transfer(job.Local,job.Remote,up,opt.Verify,st,deadline.Token,opt.ServerHash,opt.AutoHash,(error,retry)=>ChooseVerification(error,retry,deadline.Token),overwrite:job.Overwrite);
                        if(move){
                            st.SetPhase(TransferPhase.CheckingSource);
                            SafeMove.DeleteSource(sourceLock!,deadline.Token);
                            st.SetPhase(TransferPhase.SourceDeleted);
                        }
                    });
                    Log((move?I18n.T("移動完成，已刪除來源："):st.VerificationSkipped?I18n.T("完成（已跳過 SHA-256）："):I18n.T("完成："))+Path.GetFileName(job.Local),st.VerificationSkipped?"warn":"ok");
                }
                catch (OperationCanceledException) when(!cts.IsCancellationRequested) { throw new IOException(I18n.T("檔案傳輸逾時或 I/O 已取消，來源保留。")); }
                catch (OperationCanceledException) { throw; }
                catch (HostKeyException) { throw; }
                catch (Exception ex) when (cts.IsCancellationRequested) { throw new OperationCanceledException(I18n.T("傳輸已取消。"),ex,cts.Token); }
                catch (Exception ex) { if(move)st.SetPhase(TransferPhase.MoveIncomplete); Log((move?I18n.T("移動未完成（已提交的目的檔不會回滾）："):I18n.T("傳輸失敗："))+ex.Message,"error"); throw; }
                finally { st.DisableControls(); TickStats(); FinishTraffic(st); transfer=null; }
            }
            Log(I18n.T("佇列完成。"),"ok"); success=true;
        }
        catch (OperationCanceledException) { Log(I18n.T("傳輸已取消。"),"warn"); }
        catch (Exception ex) { Log(I18n.T("佇列停止：")+ex.Message,"error"); }
        finally
        {
            cancellation=null; State();
            try { if(!export){if(up||move) SetRemote(await Task.Run(()=>ReadCurrent(remoteDir))); if(!up||move) LoadLocal(localDir);} }
            catch(Exception ex) { Log(I18n.T("刷新失敗：")+ex.Message,"error"); }
            SetBusy(false);
        }
        return success;
    }
    readonly object verificationPromptGate=new();
    VerificationDecision ChooseVerification(ServerDigestUnavailable error,bool retry,CancellationToken ct)
    {
        // Multiple small-file workers may fail together. Serialize native prompts
        // on the UI thread; never let an obsolete or cancelled job make a choice.
        lock(verificationPromptGate){
            ct.ThrowIfCancellationRequested();
            return (VerificationDecision)Invoke(new Func<VerificationDecision>(()=>{
                if(ct.IsCancellationRequested||exitRequested||closing)return VerificationDecision.Stop;
                var owner=windows.TryGetValue("transfer",out var w)&&w.Form.Visible?w.Form:this;
                var prompt=error.Message+"\n\n"+I18n.T(retry?
                    "是：完整回讀（增加下載流量）；否：重試伺服器摘要；取消：停止任務。":
                    "是否改用完整回讀？這將額外下載整個檔案。");
                var answer=MessageBox.Show(owner,prompt,I18n.T("SHA-256 驗證策略"),retry?MessageBoxButtons.YesNoCancel:MessageBoxButtons.YesNo,MessageBoxIcon.Warning,retry?MessageBoxDefaultButton.Button3:MessageBoxDefaultButton.Button2);
                return answer==DialogResult.Yes?VerificationDecision.Readback:retry&&answer==DialogResult.No?VerificationDecision.RetryServer:VerificationDecision.Stop;
            }));
        }
    }
    internal static int SmallBatchCount(IReadOnlyList<Job> jobs,int start,int limit,long maxBytes)
    {
        int count=0;
        while(count<limit && start+count<jobs.Count){
            var candidate=jobs[start+count];
            if(candidate.Directory || candidate.Packed!=null || candidate.Size<0 || candidate.Size>maxBytes)break;
            count++;
        }
        return count;
    }
    internal static int SmallBatchConcurrency(int count,int requested,bool sftp) => Math.Min(Math.Max(0,count),Math.Min(sftp?8:4,Math.Max(1,requested)));
    TransferState[]? batchStates;
    long batchCompleted,batchTotal;
    readonly object batchProgressGate=new();
    string[] batchNames=[];
    async Task TransferSmallBatch(List<Job> jobs,int start,int total,bool up,Options opt,ServerSettings? server,RemoteConnection? remote,CancellationTokenSource outer)
    {
        int concurrency=SmallBatchConcurrency(jobs.Count,up?opt.Up:opt.Down,server!=null);
        var states=Enumerable.Range(0,concurrency).Select(_=>new TransferState(1,up)).ToArray();
        var slots=server==null?Array.Empty<SftpTransferSlot>():Enumerable.Range(0,concurrency).Select(_=>new SftpTransferSlot(server)).ToArray();
        var routing=server==null?null:new EndpointRouting(server.Multi);
        batchStates=states;batchNames=new string[concurrency];batchCompleted=0;batchTotal=jobs.Sum(x=>x.Size);
        previous=new long[concurrency];Array.Clear(previousPath);lastStates=new string[concurrency];lastTick=Stopwatch.GetTimestamp();lastPhase="";
        Send("job",new {index=start+1,count=total,name=I18n.F("並行處理 {0} 個小檔案",jobs.Count),up});
        try{
            await SmallFileScheduler.RunAsync(jobs.Count,concurrency,outer.Token,async (worker,index,token)=>{
                var job=jobs[index];var state=states[worker];var slot=server==null?null:slots[worker];
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TransferBudget.JobDeadline);
                Interlocked.Exchange(ref state.Completed,0);Interlocked.Exchange(ref state.Total,0);state.SetPhase(TransferPhase.Preparing);
                Volatile.Write(ref batchNames[worker],job.Local);
                try{
                    if(server!=null){
                        if(job.FolderBatch)FolderTransfer.CheckAndCreate(slot!.Control(),new(job.Local,job.Remote,false,Overwrite:job.Overwrite),up,deadline.Token);
                        await TransferEngine.RunAsync(server,job.Local,job.Remote,up,(long)opt.Chunk*1048576,opt.Verify,state,deadline.Token,
                            adaptive:false,serverHash:opt.ServerHash,verifyWorkers:1,resumeDownload:opt.Resume&&!up&&!job.FolderBatch,
                            slot:slot,autoHash:opt.AutoHash,chooseVerification:(error,retry)=>ChooseVerification(error,retry,deadline.Token),routing:routing,overwrite:job.Overwrite).ConfigureAwait(false);
                    }else{
                        if(remote is not DavRemote)throw new InvalidOperationException();
                        if(job.FolderBatch)FolderTransfer.CheckAndCreate(remote,new(job.Local,job.Remote,false,Overwrite:job.Overwrite),up,deadline.Token);
                        await Task.Run(()=>remote.Transfer(job.Local,job.Remote,up,opt.Verify,state,deadline.Token,opt.ServerHash,opt.AutoHash,(error,retry)=>ChooseVerification(error,retry,deadline.Token),overwrite:job.Overwrite),deadline.Token).ConfigureAwait(false);
                    }
                    // Expected sizes are used only for the overall progress display.
                    lock(batchProgressGate){batchCompleted+=job.Size;Interlocked.Exchange(ref state.Completed,0);}
                }catch{slot?.Dispose();throw;}
            });
            Log(I18n.F("已完成 {0} 個小檔案。",jobs.Count),"ok");
        }finally{
            TickStats();
            foreach(var state in states)FinishTraffic(state);
            batchStates=null;
            foreach(var slot in slots)slot.Dispose();
        }
    }
    void DrainTransferEvents(TransferState state)
    {
        // Phase changes are displayed by TickStats; keep other messages in the log.
        while(state.TryReadEvent(out var item))
            if(item != null && item.Kind != TransferEventKind.PhaseChanged) Log(item.Message,"warn");
    }
    object[] PathStats(TransferState[] states,double elapsed)
    {
        if(!states.Any(s=>s.MultiPath))return [];
        var result=new object[2];
        for(int i=0;i<2;i++){
            long bytes=states.Sum(s=>Interlocked.Read(ref s.PathBytes[i]));
            int active=states.Sum(s=>s.Workers.Count(w=>w.ActivePath==i+1));
            double speed=Math.Max(0,bytes-previousPath[i])/elapsed/1048576;previousPath[i]=bytes;
            result[i]=new {id=i+1,active,speed};
        }
        return result;
    }
    void TickBatchStats(TransferState[] states)
    {
        long now=Stopwatch.GetTimestamp();double elapsed=Math.Max(.001,(now-lastTick)/(double)Stopwatch.Frequency);lastTick=now;
        long done=0,total=batchTotal,flight=0,verify=0,retries=0,retryBytes=0,bytes=0;double speed=0;
        lock(batchProgressGate){done=batchCompleted+states.Sum(s=>Interlocked.Read(ref s.Completed));}
        var workers=new List<object>();
        for(int i=0;i<states.Length;i++){
            var s=states[i];var w=s.Workers[0];long current=Interlocked.Read(ref w.WireBytes);
            double rate=(current-previous[i])/elapsed/1048576;previous[i]=current;speed+=rate;bytes+=current;
            flight+=Interlocked.Read(ref w.InFlight);
            verify+=Interlocked.Read(ref s.VerificationBytes);retries+=Interlocked.Read(ref s.RetryAttempts);retryBytes+=Interlocked.Read(ref s.RetryPayloadBytes);
            workers.Add(new{id=i+1,speed=rate,bytes=current,path=w.ActivePath,status=w.Status+" · "+SecurityHardening.Visible(Path.GetFileName(Volatile.Read(ref batchNames[i])??""))});
            DrainTransferEvents(s);
        }
        double percent=total==0?0:Math.Clamp((done+(double)flight)/total*100,0,100);
        long upload=states[0].Upload?bytes:0,download=states[0].Upload?0:bytes;
        Send("stats",new{workers,paths=PathStats(states,elapsed),speed,percent,total,done,phase=I18n.T("並行傳輸小檔案"),verificationProgress=states.Any(s=>s.Verifying)?new { kind="batch",done=(long)states.Count(s=>s.Verifying),total=(long)states.Length }:null,traffic=new{upload,download,verification=verify,retries,retryBytes,sessionUp=sessionUp+upload,sessionDown=sessionDown+download,sessionVerify=sessionVerify+verify}});
    }
    long sessionUp, sessionDown, sessionVerify;
    void FinishTraffic(TransferState s)
    {
        var traffic=TrafficSnapshot.From(s);
        sessionUp+=traffic.Upload;sessionDown+=traffic.Download;sessionVerify+=traffic.Verification;
    }
    void TickStats()
    {
        if(batchStates is {} batch){TickBatchStats(batch);return;}
        if (transfer is not { } s) return;
        long now=Stopwatch.GetTimestamp(); double elapsed=Math.Max(.001,(now-lastTick)/(double)Stopwatch.Frequency); lastTick=now;
        var snapshot=s.Snapshot(); long done=snapshot.Completed,total=snapshot.Total,flight=0; double speed=0;
        var workers=new List<object>();
        for(int i=0;i<s.Workers.Length;i++)
        {
            var w=s.Workers[i]; long bytes=Interlocked.Read(ref w.WireBytes); double rate=(bytes-previous[i])/elapsed/1048576; previous[i]=bytes; speed+=rate; flight+=Interlocked.Read(ref w.InFlight);
            string status=w.Status; workers.Add(new { id=w.Id,speed=rate,bytes,status,path=w.ActivePath });
            if(lastStates[i]!=status && !status.StartsWith("Chunk ") && status!="Waiting") Log($"{(settings!=null?"TCP":"Worker")} #{w.Id:00} · {I18n.Status(status)}"); lastStates[i]=status;
        }
        DrainTransferEvents(s);
        if(lastPhase!=snapshot.Phase.Label) { lastPhase=snapshot.Phase.Label; Log(I18n.Status(snapshot.Phase.Label)); }
        double percent=total==0 ? (snapshot.Phase.Phase is TransferPhase.Completed or TransferPhase.SourceDeleted ? 100 : 0) : Math.Clamp((done+(double)flight)/total*100,0,100);
        var traffic=TrafficSnapshot.From(s);
        Send("stats",new { controlId=s.ControlId,canReset=cancellation is {IsCancellationRequested:false}&&s.CanReset,canSkip=cancellation is {IsCancellationRequested:false}&&s.CanSkip, workers,paths=PathStats([s],elapsed),speed,percent,total,done,phase=snapshot.Phase.Label, verificationProgress=s.Verifying?new {kind=snapshot.Phase.Phase==TransferPhase.ServerVerification?"server":snapshot.Phase.Phase==TransferPhase.LocalVerification?"local":"readback",done=Interlocked.Read(ref s.VerificationDone),total=Interlocked.Read(ref s.VerificationTotal)}:null, traffic=new { upload=traffic.Upload,download=traffic.Download,verification=traffic.Verification,retries=traffic.Retries,retryBytes=snapshot.RetryPayloadBytes,sessionUp=sessionUp+traffic.Upload,sessionDown=sessionDown+traffic.Download,sessionVerify=sessionVerify+traffic.Verification } });
    }
}
