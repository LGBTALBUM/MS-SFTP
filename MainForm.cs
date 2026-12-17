using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MsSftp;

internal sealed partial class MainForm : Form
{
    const string Origin = "https://ms-sftp.local/";
    readonly WebView2 view = new() { Dock = DockStyle.Fill };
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
    RemoteConnection? alternate;
    bool Connected => settings != null || alternate != null;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MS-SFTP");
    Dictionary<string, string> pins = new(StringComparer.OrdinalIgnoreCase);
    ServerSettings? settings;
    string localDir = "", remoteDir = "";
    List<Entry> locals = [], remotes = [];
    bool busy, closing;
    CancellationTokenSource? cancellation;
    TransferState? transfer;
    long[] previous = [];
    string[] lastStates = [];
    long lastTick;
    string lastPhase = "";
    internal record Entry(string Name, string Path, bool Directory, long Size, bool Regular = true, DateTimeOffset? Modified = null);
    record Options(int Up, int Down, int Chunk, bool Verify, bool Adaptive, bool ServerHash);
    record Job(string Local, string Remote);

    public MainForm()
    {
        I18n.Load(dataDir);
        Text = "MS SFTP · Multi-Stream SFTP Client v1.0.0";
        Icon = AppIcon;
        Width = 940; Height = 500; MinimumSize = new Size(530, 300); StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(view);
        Shown += async (_, _) => await Initialize();
        timer.Tick += (_, _) => { if (!nativeExportInProgress) { FlushLogs(); PollShellExport(); TickStats(); RefreshCache(); } };
        FormClosing += (_, e) => { if (nativeExportInProgress) { e.Cancel=true; return; } if (busy) { e.Cancel = true; cancellation?.Cancel(); Log(I18n.T("正在等待目前操作結束；完成後可關閉視窗。"), "warn"); } else { closing=true; foreach(var w in windows.Values) w.Form.Close(); alternate?.Dispose(); dragCache?.Dispose(); timer.Stop(); } };
    }
    async Task Initialize()
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            TransferBudget.Load(dataDir);
            // Run before any drag sessions can start. Other running instances hold leases.
            try { int removed=await Task.Run(()=>{Cache.EnsureRoot();return Cache.Sweep(TransferBudget.CacheTtl);});
                if(removed>0)EnqueueLog(I18n.F("已清理 {0} 個過期拖曳暫存工作階段。",removed),"info"); }
            catch(Exception ex){EnqueueLog(I18n.T("暫存清理失敗：")+ex.Message,"warn");}
            var pinFile = Path.Combine(dataDir, "known-hosts.json");
            if (File.Exists(pinFile)) pins = new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(pinFile)) ?? new(), StringComparer.OrdinalIgnoreCase);
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dataDir, "WebView2"));
            EnqueueLog(I18n.F("執行環境：WebView2 {0} · .NET {1}",environment.BrowserVersionString,System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription),"info");
            await InitView(view, "connection");
            timer.Start();RefreshCache(true);
        }
        catch (Exception ex) { MessageBox.Show(this, I18n.T("無法初始化 WebView2 或信任資料：\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
    string Page(string id) => Origin + "index.html?window=" + id;
    async Task InitView(WebView2 web, string id)
    {
        await web.EnsureCoreWebView2Async(environment);
        var core=web.CoreWebView2;
        EmbeddedWeb.Install(core,Page(id));
        core.Settings.AreDevToolsEnabled=false; core.Settings.AreHostObjectsAllowed=false; core.Settings.AreDefaultScriptDialogsEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false; core.Settings.IsGeneralAutofillEnabled=false;
        core.NavigationStarting += (_,e)=> { if(e.Uri!=Page(id)) e.Cancel=true; };
        core.NewWindowRequested += (_,e)=>e.Handled=true; core.DownloadStarting += (_,e)=>e.Cancel=true;
        core.PermissionRequested += (_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += (_,e)=>Receive(id,e);
        web.AllowExternalDrop=true; core.Navigate(Page(id));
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
    static bool CanReceive(string id,string type)=>type switch {
        "log"=>id=="logs", "job" or "stats"=>id=="transfer",
        "cache" or "windows" or "clearPassword" or "profile" or "forgot"=>id=="connection", _=>true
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
    void State(){Send("state",new {busy,connected=Connected,cancellable=cancellation!=null&&!cancellation.IsCancellationRequested,protocol=alternate?.Protocol??"sftp"}); UpdateExportControls();}
    void PublishWindows()=>Send("windows",windows.ToDictionary(x=>x.Key,x=>x.Value.Form.Visible));
    async Task Toggle(string id)
    {
        if(id is not ("local" or "remote" or "transfer" or "logs")) return;
        if(windows.TryGetValue(id,out var existing)) { if(existing.Form.Visible) existing.Form.Hide(); else {existing.Form.Show(); if(existing.Form.WindowState==FormWindowState.Minimized) existing.Form.WindowState=FormWindowState.Normal; existing.Form.Activate();} PublishWindows(); return; }
        var title=id switch {"local"=>I18n.T("本機 Local"),"remote"=>I18n.T("遠端 Remote"),"transfer"=>I18n.T("傳輸狀態 Transfer"),_=>I18n.T("狀態記錄 Session Log")};
        var f=new Form {Text="MS SFTP · "+title, Width=id=="logs"?750:650, Height=id=="logs"?350:500,MinimumSize=new Size(330,220),StartPosition=FormStartPosition.WindowsDefaultLocation,ShowInTaskbar=true};
        f.Icon=AppIcon;
        var web=new WebView2 {Dock=DockStyle.Fill}; f.Controls.Add(web);
        // An actual WinForms OLE drop target, independent of the WebView2 renderer.
        if(id is "local" or "remote") AddNativeDropTarget(f,id);
        if(id is "local" or "remote") AddExportBar(f,id);
        windows[id]=(f,web); UpdateExportControls();
        f.FormClosing+=(_,e)=>{if(!closing){e.Cancel=true;f.Hide();PublishWindows();}};
        f.Show(); PublishWindows();
        try {await InitView(web,id);} catch {readyWindows.Remove(id);windows.Remove(id);f.Dispose();PublishWindows();throw;}
    }
    void AddNativeDropTarget(Form form,string side)
    {
        var strip=new Label { Dock=DockStyle.Bottom, Height=38, TextAlign=ContentAlignment.MiddleCenter,
            BackColor=Color.FromArgb(255,239,247), ForeColor=Color.FromArgb(125,85,112),
            Text=side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"), AllowDrop=true };
        form.Controls.Add(strip); strip.SendToBack(); dropStrips[side]=strip;
        void Preview(DragEventArgs e)
        {
            bool allowed=(e.AllowedEffect&DragDropEffects.Copy)!=0 && (CanInternalNativeDrop(side) ||
                (!nativeExportInProgress && side=="remote" && Connected&&!busy&&e.Data?.GetDataPresent(DataFormats.FileDrop)==true));
            // Never ask Explorer to delete its files. The backend owns all deletion.
            e.Effect=allowed?DragDropEffects.Copy:DragDropEffects.None;
            strip.BackColor=allowed?Color.FromArgb(248,199,224):Color.FromArgb(255,239,247);
            strip.Text=allowed?((e.KeyState&4)!=0?I18n.T("放開以確認安全移動或複製"):I18n.T("放開以複製")):(side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"));
        }
        strip.DragEnter+=(_,e)=>Preview(e); strip.DragOver+=(_,e)=>Preview(e);
        void Reset(){strip.BackColor=Color.FromArgb(255,239,247);strip.Text=(side=="remote"?I18n.T("原生拖放區 · 拖入上傳 / Shift 確認移動"):I18n.T("原生拖放區 · 拖入遠端檔案 / 保留來源"));}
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
        if(!Connected||busy)throw new IOException(I18n.T("請先連線，並等待目前任務完成。"));
        var files=paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(4097).ToList();
        if(files.Count>4096)throw new IOException(I18n.T("選取檔案數超過安全限制。"));
        if(files.Count==0||files.Any(p=>!Path.IsPathFullyQualified(p)||!File.Exists(p)||IsExportCachePath(p)))throw new IOException(I18n.T("只接受檔案總管中的一般檔案，不支援資料夾。"));
        await TransferJobs(files.Select(p=>MakeJob(new Entry(Path.GetFileName(p),p,false,0),true)).ToList(),true,currentOptions,move);
    }
    void Replay(string id)
    {
        To(id,Pack("language",I18n.Payload()));
        To(id,Pack("init",new {dragToken=(id is "local" or "remote")?dragToken:"",options=currentOptions}));
        foreach(var (type,value) in snapshots) if(CanReceive(id,type))To(id,value);
        if(id is "local" or "remote"){bool local=id=="local";To(id,Pack("pane",new {side=id,path=local?localDir:remoteDir,entries=local?locals:remotes}));}
        if(id=="logs") foreach(var line in logs) To(id,line);
        if(id=="connection") RestoreLogin();
    }
    void RestoreLogin(){try{var profile=CredentialStore.Load(dataDir);if(profile!=null)To("connection",Pack("profile",new {profile.Protocol,profile.Host,profile.Port,profile.User,profile.Root,hasSavedPassword=true}));}catch(Exception ex){Log(I18n.T("無法讀取儲存的登入資料：")+ex.Message,"error");}}
    void SetBusy(bool value) { busy = value; State(); }
    static string Str(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    static int Int(JsonElement e, string name, int min, int max) { var n = e.GetProperty(name).GetInt32(); if (n < min || n > max) throw new ArgumentException($"{name}: {min}–{max}"); return n; }
    static Options ReadOptions(JsonElement e) => new(Int(e,"up",1,64), Int(e,"down",1,64), Int(e,"chunk",1,256), e.GetProperty("verify").GetBoolean(),e.TryGetProperty("adaptive",out var a)&&a.GetBoolean(),e.TryGetProperty("serverHash",out var h)&&h.GetBoolean());
    internal static bool AllowedAction(string id,string action)=>action=="ready"||(id switch {
        "connection"=>action is "connect" or "disconnect" or "language" or "toggle" or "options" or "forget",
        "local"=>action is "local" or "selection" or "nativeDrag" or "upload" or "download",
        "remote"=>action is "remote" or "selection" or "nativeDrag" or "upload" or "download" or "externalDrop" or "dropError",
        "transfer"=>action=="cancel", _=>false
    });
    async void Receive(string id, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Page(id)) return;
        try
        {
            string raw=args.WebMessageAsJson;
            if(raw.Length>2*1024*1024)throw new IOException(I18n.T("介面訊息超過安全限制。"));
            using var doc = JsonDocument.Parse(raw);
            var e = doc.RootElement;
            var action = Str(e,"action");
            if(!AllowedAction(id,action)){Log(I18n.F("已拒絕未授權的介面操作：{0}",id),"warn");return;}
            if(e.TryGetProperty("paths",out var requested)&& (requested.ValueKind!=JsonValueKind.Array||requested.GetArrayLength()>4096))throw new IOException(I18n.T("選取檔案數超過安全限制。"));
            if(action=="ready") { if(!readyWindows.Add(id)) return; if(id=="connection") {Log(I18n.T("MS SFTP v1.0.0 已啟動")); State(); try{LoadLocal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));}catch(Exception ex){Log(ex.Message,"error");} PublishWindows();} Replay(id); return; }
            if(nativeExportInProgress){
                if(action=="externalDrop"&&id=="remote"&&activeNativeSide=="local")AcceptInternalNativeDrop(id,WantsMove(e));
                return;
            }
            if(action=="language" && id=="connection") {
                if(busy) {To(id,Pack("language",I18n.Payload()));return;}
                try { I18n.Set(dataDir,Str(e,"locale")); }
                catch(Exception ex) { Log(I18n.T("無法儲存語言設定：")+ex.Message,"error");To(id,Pack("language",I18n.Payload()));return; }
                foreach(var (key,w) in windows) w.Form.Text="MS SFTP · "+I18n.T(key switch {"local"=>"本機 Local","remote"=>"遠端 Remote","transfer"=>"傳輸狀態 Transfer",_=>"狀態記錄 Session Log"});
                foreach(var (key,label) in dropStrips) label.Text=I18n.T(key=="remote"?"原生拖放區 · 拖入上傳 / Shift 確認移動":"原生拖放區 · 拖入遠端檔案 / 保留來源");
                UpdateExportControls(); Send("language",I18n.Payload());Log(I18n.T("語言已變更。"));return;
            }
            if(action=="selection" && id is ("local" or "remote")){SetSelection(id,e);return;}
            if(action=="nativeDrag" && id is ("local" or "remote")){RequestRowDrag(id,e);return;}
            if(action=="toggle" && id=="connection") {await Toggle(Str(e,"window"));return;}
            if(action=="options" && id=="connection" && !busy) {currentOptions=ReadOptions(e);return;}
            if(action=="forget" && id=="connection" && !busy && !Connected) {CredentialStore.Forget(dataDir);To(id,Pack("forgot",new{}));Log(I18n.T("已移除儲存的登入資料。"));return;}
            if (action == "cancel") { cancellation?.Cancel(); State(); Log(I18n.T("取消已要求，等待目前 I/O 結束。"), "warn"); return; }
            if(action=="dropError"&&id=="remote"){Log(I18n.T("WebView2 拖放失敗：")+Str(e,"message")+I18n.T("；可改拖至遠端窗口底部的原生拖放區。"),"warn");return;}
            if (busy) {if(action is "externalDrop" or "upload" or "download")Log(I18n.T("目前有傳輸任務，未接受拖放。"),"warn");return;}
            switch (action)
            {
                case "connect": if (!Connected && id=="connection") await ConnectServer(e); break;
                case "disconnect": ClearExportSelection("remote"); settings = null; alternate?.Dispose(); alternate=null; remotes.Clear(); remoteDir = ""; PublishPane(false); State(); RestoreLogin(); Log(I18n.T("已中斷連線")); break;
                case "local": LoadLocal(Str(e,"path")); break;
                case "remote": await NavigateRemote(Str(e,"path")); break;
                case "upload": case "download":
                    if (!Connected) throw new InvalidOperationException(I18n.T("請先連線。"));
                    bool up = action == "upload";
                    bool hasToken=e.TryGetProperty("dragToken",out var token);
                    if((hasToken&&token.GetString()!=dragToken)||(!hasToken&&id!=(up?"local":"remote")))throw new IOException(I18n.T("無效拖放來源。"));
                    var list = up ? locals : remotes;
                    var entries = e.GetProperty("paths").EnumerateArray().Select(p => list.FirstOrDefault(x => x.Path == p.GetString()) ?? throw new IOException(I18n.T("檔案列表已變更，請重新選取。"))).Distinct().ToList();
                    if (entries.Count == 0 || entries.Any(x => x.Directory || !x.Regular)) throw new IOException(I18n.T("請選取一般檔案（不支援資料夾）。"));
                    await TransferJobs(entries.Select(x => MakeJob(x, up)).ToList(), up, currentOptions, WantsMove(e) && e.TryGetProperty("dragToken",out _)); break;
                case "externalDrop":
                    if(id!="remote")break;
                    var files = args.AdditionalObjects?.Select(f => f switch { CoreWebView2File file => file.Path, FileInfo info => info.FullName, _ => "" }).ToList() ?? [];
                    await ExternalDrop(files,WantsMove(e)); break;
            }
        }
        catch (Exception ex) { Log(ex.Message,"error"); }
    }
    void PublishPane(bool local) => To(local?"local":"remote",Pack("pane",new {side=local?"local":"remote",path=local?localDir:remoteDir,entries=local?locals:remotes}));
    void LoadLocal(string path)
    {
        var dir = new DirectoryInfo(path);
        var entries = new List<Entry>();
        if (dir.Parent != null) entries.Add(new("..",dir.Parent.FullName,true,0));
        entries.AddRange(TransferBudget.BoundedList(dir.EnumerateFileSystemInfos()).OrderByDescending(x=>x is DirectoryInfo).ThenBy(x=>x.Name).Select(x=>new Entry(x.Name,x.FullName,x is DirectoryInfo,x is FileInfo f?f.Length:0,Modified:x.LastWriteTimeUtc)));
        ClearExportSelection("local"); localDir = dir.FullName; locals = entries; PublishPane(true);
    }
    static (string Path, List<Entry> Entries) ReadRemote(ServerSettings s, string path)
    {
        using var c = s.Connect(); c.ChangeDirectory(path); string actual = c.WorkingDirectory;
        var entries = new List<Entry>();
        if (actual != "/") entries.Add(new("..",TransferEngine.JoinRemote(actual,".."),true,0));
        entries.AddRange(TransferBudget.BoundedList(c.ListDirectory(actual).Where(x=>x.Name is not "." and not "..")).OrderByDescending(x=>x.IsDirectory).ThenBy(x=>x.Name).Select(x=>new Entry(x.Name,x.FullName,x.IsDirectory,x.Length,x.IsRegularFile,x.LastWriteTimeUtc)));
        return (actual,entries);
    }
    void SetRemote((string Path,List<Entry> Entries) r) { ClearExportSelection("remote"); remoteDir=r.Path; remotes=r.Entries; PublishPane(false); }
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
        bool remember=e.GetProperty("remember").GetBoolean(); currentOptions=ReadOptions(e);
        if(e.TryGetProperty("useSavedPassword",out var use)&&use.ValueKind==JsonValueKind.True&&password.Length==0){
            var saved=CredentialStore.Load(dataDir);
            if(saved==null||saved.Protocol!=protocol||saved.Host!=host||saved.Port!=port||saved.User!=user||saved.Root!=root)
                throw new IOException(I18n.T("儲存的登入資料與目前連線不符，請重新輸入密碼。"));
            password=saved.Password;
        }
        var profile=new LoginProfile(protocol,host,port,user,password,root);
        if(protocol!="sftp") { await ConnectAlternate(profile,remember);return; }
        if (host.Length==0 || user.Length==0) throw new ArgumentException(I18n.T("請填入 Host 和 User。"));
        string key=$"[{host.ToLowerInvariant()}]:{port}";
        var s = new ServerSettings(host,port,user,password,pins.GetValueOrDefault(key) ?? "");
        SetBusy(true); Log(I18n.F("連線至 {0}:{1} …", host, port));
        try
        {
            (string Path,List<Entry> Entries) result;
            try { result=await Task.Run(()=>ReadRemote(s,".")); }
            catch (HostKeyException ex)
            {
                if (s.Fingerprint.Length!=0) throw new IOException(I18n.F("Host Key 已變更，拒絕連線。\n原指紋：{0}\n新指紋：{1}\n請先經可信管道核對，再手動管理 known-hosts.json。", s.Fingerprint, ex.Observed));
                var choice = MessageBox.Show(this,I18n.F("首次連線至 {0}:{1}\n\nSSH Host Key：\n{2}\n\n請先透過可信管道確認指紋。\n是：信任並儲存\n否：僅本次連線信任\n取消：拒絕連線", host, port, ex.Observed), I18n.T("SSH Host Key 信任確認"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
                if (choice==DialogResult.Cancel) { Log(I18n.T("已拒絕未驗證的 Host Key。"),"warn"); return; }
                s=s with { Fingerprint=ex.Observed };
                result=await Task.Run(()=>ReadRemote(s,"."));
                if (choice==DialogResult.Yes) SavePin(key,s.Fingerprint);
                Log(choice==DialogResult.Yes ? I18n.T("已儲存 SSH Host Key。") : I18n.T("僅此次工作階段信任 SSH Host Key。"));
            }
            settings=s; SetRemote(result); SaveLogin(profile,remember); Send("clearPassword",new {}); Log(I18n.F("已連線：{0}:{1} · {2}", host, port, s.Fingerprint),"ok");
        }
        finally { SetBusy(false); }
    }
    void SaveLogin(LoginProfile profile,bool remember)
    {
        try {if(remember) CredentialStore.Save(dataDir,profile); else CredentialStore.Forget(dataDir);}
        catch(Exception ex){Log(I18n.T("登入成功，但無法更新密碼儲存：")+ex.Message,"warn");}
    }
    async Task ConnectAlternate(LoginProfile p,bool remember)
    {
        if(p.Protocol is "ftp" or "http") if(MessageBox.Show(this,I18n.T("此協定不加密傳輸，帳密及檔案可能被讀取。仍要連線？"),I18n.T("未加密連線"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        SetBusy(true); RemoteConnection? candidate=null;
        try {candidate=await Task.Run(()=>RemoteConnection.Create(p));if(p.Protocol=="smb"){var security=await SmbSecurity.InspectAsync(p.Host.Trim(),p.Root.Trim('/','\\'));Log(security.Message,security.Protected?"info":"warn");}var result=await Task.Run(()=>candidate.List("/"));alternate=candidate;candidate=null;SetRemote(result);SaveLogin(p,remember);Send("clearPassword",new{});Log(I18n.F("已連線：{0} · {1}", p.Protocol, p.Host),"ok");}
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
        if(SecurityHardening.Suspicious(x.Name))Log(I18n.F("檔名包含不可見或方向控制字元：{0}",SecurityHardening.Visible(x.Name)),"warn");
        if (!up && !SafeWindowsName(x.Name)) throw new IOException(I18n.T("不安全的 Windows 檔名：")+x.Name);
        return new(up ? x.Path : Path.Combine(localDir,x.Name), up ? TransferEngine.JoinRemote(remoteDir,x.Name) : x.Path);
    }
    async Task<bool> TransferJobs(List<Job> jobs,bool up,Options opt,bool move=false,bool export=false)
    {
        if (!Connected || jobs.Count==0) return false;
        bool success=false;
        var s=settings; var other=alternate;
        // No protocol-independent safe remote deletion exists. Offer a non-destructive copy instead.
        using var cts=new CancellationTokenSource(); cancellation=cts; SetBusy(true);
        if(move){
            string prompt=up&&s!=null?I18n.F("只有在你信任 {0}:{1} 的儲存行為時才可移動。即使 SHA-256 一致，伺服器仍可能遺失資料。確定驗證後刪除本機來源？",s.Host,s.Port):I18n.T("此協定或方向暫停自動刪除來源。改為複製並保留原檔？");
            if(up&&s!=null)prompt+="\n\n"+I18n.F("涉及 {0} 個檔案：",jobs.Count)+"\n"+string.Join("\n",jobs.Take(5).Select(j=>j.Local+" → "+j.Remote))+(jobs.Count>5?"\n…":"");
            if(MessageBox.Show(this,prompt,I18n.T("安全移動確認"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){cancellation=null;SetBusy(false);return false;}
            if(!up||s==null){move=false;Log(I18n.T("已改為複製，來源保留。"),"warn");}else opt=opt with {Verify=true};
        }
        Log(I18n.F("{0} · {1}佇列：{2} 個檔案，{3} 條 worker / 每檔。", I18n.T(move?"移動（強制 SHA-256）":"複製"), I18n.T(up?"上傳":"下載"), jobs.Count, (s!=null?(up?opt.Up:opt.Down):1)));
        try
        {
            for (int i=0;i<jobs.Count;i++)
            {
                cts.Token.ThrowIfCancellationRequested(); var job=jobs[i];
                var st=new TransferState(s!=null?(up?opt.Up:opt.Down):1); transfer=st; previous=new long[st.Workers.Length]; lastStates=new string[st.Workers.Length]; lastTick=Stopwatch.GetTimestamp(); lastPhase="";
                Send("job",new { index=i+1,count=jobs.Count,name=Path.GetFileName(job.Local),up });
                Log($"[{i+1}/{jobs.Count}] {(up?"↑":"↓")} {job.Local} ↔ {job.Remote}");
                try
                {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    deadline.CancelAfter(TransferBudget.JobDeadline);
                    await Task.Run(async ()=>{
                        using FileStream? sourceLock=move?SafeMove.OpenSource(job.Local):null;
                        if(s!=null) await TransferEngine.RunAsync(s,job.Local,job.Remote,up,(long)opt.Chunk*1048576,opt.Verify,st,deadline.Token,sourceLock,opt.Adaptive,opt.ServerHash,opt.Down);
                        else other!.Transfer(job.Local,job.Remote,up,opt.Verify,st,deadline.Token,opt.ServerHash);
                        if(move){
                            st.Phase="Verified; checking source before deletion";
                            SafeMove.DeleteSource(sourceLock!,deadline.Token);
                            st.Phase="Completed (source deleted)";
                        }
                    });
                    Log((move?I18n.T("移動完成，已刪除來源："):I18n.T("完成："))+Path.GetFileName(job.Local),"ok");
                }
                catch (OperationCanceledException) when(!cts.IsCancellationRequested) { throw new IOException(I18n.T("檔案傳輸逾時或 I/O 已取消，來源保留。")); }
                catch (OperationCanceledException) { throw; }
                catch (HostKeyException) { throw; }
                catch (Exception ex) when (cts.IsCancellationRequested) { throw new OperationCanceledException(I18n.T("傳輸已取消。"),ex,cts.Token); }
                catch (Exception ex) { if(move)st.Phase="Move incomplete; see log"; Log((move?I18n.T("移動未完成（已提交的目的檔不會回滾）："):I18n.T("傳輸失敗："))+ex.Message,"error"); throw; }
                finally { TickStats(); transfer=null; }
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
    void TickStats()
    {
        if (transfer is not { } s) return;
        long now=Stopwatch.GetTimestamp(); double elapsed=Math.Max(.001,(now-lastTick)/(double)Stopwatch.Frequency); lastTick=now;
        long done=Interlocked.Read(ref s.Completed),total=Interlocked.Read(ref s.Total),flight=0; double speed=0;
        var workers=new List<object>();
        for(int i=0;i<s.Workers.Length;i++)
        {
            var w=s.Workers[i]; long bytes=Interlocked.Read(ref w.WireBytes); double rate=(bytes-previous[i])/elapsed/1048576; previous[i]=bytes; speed+=rate; flight+=Interlocked.Read(ref w.InFlight);
            string status=w.Status; workers.Add(new { id=w.Id,speed=rate,bytes,status });
            if(lastStates[i]!=status && !status.StartsWith("Chunk ") && status!="Waiting") Log($"{(settings!=null?"TCP":"Worker")} #{w.Id:00} · {I18n.Status(status)}"); lastStates[i]=status;
        }
        while(s.Events.TryDequeue(out var message)) Log(message,"warn");
        if(lastPhase!=s.Phase) { lastPhase=s.Phase; Log(I18n.Status(s.Phase)); }
        double percent=total==0 ? (s.Phase.StartsWith("Completed")?100:0) : Math.Clamp((done+(double)flight)/total*100,0,100);
        Send("stats",new { workers,speed,percent,total,done,phase=s.Phase });
    }
}
