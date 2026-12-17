using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using MsSftp;

internal static class Program
{
    static int failed, passed;
    static string root = "";
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Reject<T>(Action action) where T:Exception { try { action(); } catch(T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    static void Test(string name, Action action) { try { action(); passed++; Console.WriteLine("PASS " + name); } catch(Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); } }
    [STAThread]
    static int Main(string[] args)
    {
        if(!OperatingSystem.IsWindows())return 2;
        int seed=args.Length==0?9471:int.Parse(args[0]);
        root=Path.Combine(Path.GetTempPath(),"MS-SFTP-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        Console.WriteLine($"Seed={seed}; runtime={Environment.Version}; scratch={root}");
        try {
            File.WriteAllText(Path.Combine(root,"transfer-limits.json"),"""{"MinimumFreeBytes":0,"MaximumFileBytes":4096,"MaximumDirectoryEntries":4,"MaximumDragCacheBytes":8192}""");
            TransferBudget.Load(root);
            Test("bridge permission matrix",Bridge);
            Test("filename and Unicode",Names);
            Test("embedded resources and four locales",Resources);
            Test("DPAPI isolated round trip",Credentials);
            Test("budget and unknown lengths",Budget);
            Test("cache active reader and release",Cache);
            Test("safe move handle and cancellation",Move);
            Test("COM descriptor and format enumeration",()=>Formats(seed));
            Test("COM HGLOBAL / IStream / async lifecycle",Lifecycle);
            Test("bounded streaming: parallel window, seek, clone, EOF, cancellation",Streaming);
            Test("adaptive policy and retry ownership",Adaptive);
            Test("server hash command and strict response parsing",HashCommands);
            Test("WebDAV loopback valid and hostile listings",DavListings);
            Test("WebDAV loopback bounded downloads",DavDownloads);
        } finally { try { Directory.Delete(root,true); } catch(Exception e){failed++;Console.WriteLine("FAIL scratch cleanup: "+e.Message);} }
        Console.WriteLine($"{passed} passed, {failed} failed");return failed==0?0:1;
    }
    static void Bridge()
    {
        var expected=new Dictionary<string,string[]> { ["connection"]=["connect","disconnect","language","toggle","options","forget"], ["local"]=["local","selection","nativeDrag","upload","download"], ["remote"]=["remote","selection","nativeDrag","upload","download","externalDrop","dropError"], ["transfer"]=["cancel"], ["logs"]=[] };
        var actions=expected.Values.SelectMany(x=>x).Append("ready").Append("unknown").Distinct();
        foreach(var pair in expected)foreach(var action in actions)Check(MainForm.AllowedAction(pair.Key,action)==(action=="ready"||pair.Value.Contains(action)),pair.Key+":"+action);
        Check(!MainForm.AllowedAction("unknown","download"),"unknown window");
    }
    static void Names()
    {
        foreach(string n in new[]{"..","CON.txt","LPT¹.txt","a:b","a/b","x.","x ","a\\b","\0"})Check(!MainForm.SafeWindowsName(n),"accepted unsafe name");
        foreach(string n in new[]{"繁體中文.txt","日本語.txt","Català.txt","file2.txt"})Check(MainForm.SafeWindowsName(n)&&!SecurityHardening.Suspicious(n),n);
        Check(SecurityHardening.Visible("a\u202eb\u200bc\n")=="a[U+202E]b[U+200B]c[U+000A]","visible escapes");
    }
    static void Resources()
    {
        foreach(string asset in new[]{"index.html","app.js","app.css","i18n.json","favicon.svg","icon.png"})using(var stream=EmbeddedWeb.Open(asset))Check(stream.Length>0,asset);
        Reject<IOException>(()=>EmbeddedWeb.Open("../MainForm.cs"));
        foreach(string locale in new[]{"zh-TW","en-GB","ja-JP","ca-ES"}) { I18n.Set(root,locale); Check(I18n.T("MS SFTP v1.0.0 已啟動").Contains("1.0.0"),locale); }
        I18n.Set(root,"zh-TW");
    }
    static void Credentials()
    {
        var p=new LoginProfile("sftp","example.invalid",22,"test","fixture-only-password","/");CredentialStore.Save(root,p);
        Check(CredentialStore.Load(root)==p,"round trip");Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root,"login.dpapi"))).Contains(p.Password),"plaintext found");CredentialStore.Forget(root);Check(CredentialStore.Load(root)==null,"forget");
    }
    static void Budget()
    {
        string p=Path.Combine(root,"budget.bin");Reject<IOException>(()=>TransferBudget.MaxForOutput(p,4097));
        using(var output=new TransferBudget.Output(p,-1)){output.Write(new byte[4096]);Reject<IOException>(()=>output.WriteByte(1));output.Complete();}
        Check(new FileInfo(p).Length==4096,"overflow written");Reject<IOException>(()=>TransferBudget.BoundedList(Enumerable.Range(0,5)));Reject<IOException>(()=>TransferBudget.ValidateLength(2,1));
    }
    static void Cache()
    {
        using var cache=new DragCache(TransferBudget.DragCachePath);string folder=cache.CreateFolder();string p=Path.Combine(folder,"x");File.WriteAllBytes(p,new byte[16]);
        using(var reader=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){cache.Release(folder);cache.Sweep(TimeSpan.FromHours(24));Check(File.Exists(p),"active cache deleted");}
        cache.Sweep(TimeSpan.FromHours(24));Check(!Directory.Exists(folder),"released cache retained");
        Reject<IOException>(()=>TransferBudget.CheckExportSelection(new long[]{4096,4096,1},false));
    }
    static void Move()
    {
        string p=Path.Combine(root,"move.txt");File.WriteAllText(p,"fixture");
        using(var source=SafeMove.OpenSource(p)){using var c=new CancellationTokenSource();c.Cancel();Reject<OperationCanceledException>(()=>SafeMove.DeleteSource(source,c.Token));}
        Check(File.Exists(p),"cancel deleted source");
        using(var source=SafeMove.OpenSource(p)){Reject<IOException>(()=>{using var w=new FileStream(p,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);});SafeMove.DeleteSource(source,CancellationToken.None);}
        Check(!File.Exists(p),"handle delete failed");
    }
    const int InvalidArg=unchecked((int)0x80070057);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterClipboardFormat(string name);
    [DllImport("ole32.dll")]static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    static FORMATETC F(string name,TYMED medium,int i=-1)=>new(){cfFormat=unchecked((short)RegisterClipboardFormat(name)),dwAspect=DVASPECT.DVASPECT_CONTENT,lindex=i,tymed=medium};
    static VirtualFileDrop Drop(VirtualFileDrop.Item[] items,Func<int,string>? materialize=null,Func<bool>? released=null)=>new(items,materialize??(_=>throw new Exception("unexpected materialization")),released??(()=>false),_=>{},_=>{});
    static void Formats(int seed)
    {
        var items=new VirtualFileDrop.Item[]{new("a.txt",(1L<<40)+7),new("日本語.txt",-1)};
        byte[] d=VirtualFileDrop.BuildDescriptor(items);Check(d.Length==1188,"descriptor length");Check(BinaryPrimitives.ReadUInt32LittleEndian(d)==2,"count");Check(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(68))==256&&BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(72))==7,"64-bit size");
        Reject<IOException>(()=>VirtualFileDrop.BuildDescriptor([new(new string('x',260),0)]));
        var drop=Drop(items);var e=drop.EnumFormatEtc(DATADIR.DATADIR_GET);var b=new FORMATETC[1];int[] fetched=[0];
        Check(e.Skip(-1)==InvalidArg,"negative skip");Check(e.Next(2,b,fetched)==InvalidArg,"short output array");Check(e.Next(1,b,fetched)==0&&b[0].cfFormat==F("FileGroupDescriptorW",TYMED.TYMED_HGLOBAL).cfFormat,"cursor corrupted");e.Clone(out var clone);Check(clone.Next(1,b,fetched)==0&&b[0].lindex==0,"clone");
        var rng=new Random(seed);
        for(int n=0;n<10000;n++){
            int index=rng.Next(-4,6);var medium=(TYMED)rng.Next(0,128);var f=F("FileContents",medium,index);if(n%4==0)f.dwAspect=(DVASPECT)0;
            Check((drop.QueryGetData(ref f)==0)==(index>=0&&index<2&&(medium&TYMED.TYMED_ISTREAM)!=0&&f.dwAspect==DVASPECT.DVASPECT_CONTENT),"QueryGetData invariant");
            e.Reset();int skip=rng.Next(-5,12);Check(e.Skip(skip)==(skip<0?InvalidArg:skip<=5?0:1),"Skip result");int hr=e.Next(1,b,fetched);Check(hr==(skip>=5?1:0),"enumeration after skip");
        }
    }
    static void Lifecycle()
    {
        string p=Path.Combine(root,"stream.txt");File.WriteAllText(p,"fixture");int calls=0;bool released=false;
        var drop=Drop([new("stream.txt",7)],_=>{calls++;return p;},()=>released);
        var desc=F("FileGroupDescriptorW",TYMED.TYMED_HGLOBAL);drop.GetData(ref desc,out var descriptor);try{Check(descriptor.tymed==TYMED.TYMED_HGLOBAL&&descriptor.unionmember!=IntPtr.Zero,"descriptor medium");}finally{ReleaseStgMedium(ref descriptor);}
        var f=F("FileContents",TYMED.TYMED_ISTREAM,0);Reject<COMException>(()=>drop.GetData(ref f,out _));Check(calls==0,"download on hover");
        Check(drop.SetAsyncMode(true)==0&&drop.StartOperation(IntPtr.Zero)==0,"start");released=true;drop.FinishDrag();
        drop.GetData(ref f,out var medium);try{Check(medium.tymed==TYMED.TYMED_ISTREAM&&medium.unionmember!=IntPtr.Zero&&calls==1,"stream medium");}finally{ReleaseStgMedium(ref medium);}
        Check(drop.HasOutstandingWork&&drop.ExpireIfNeeded(true,TimeSpan.Zero)&&!drop.HasOutstandingWork,"watchdog");Reject<COMException>(()=>drop.GetData(ref f,out _));Check(calls==1,"expired session materialized");Check(drop.EndOperation(0,IntPtr.Zero,1)==0&&drop.EndOperation(0,IntPtr.Zero,1)!=0,"end once");Check(File.Exists(p),"source deleted");
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int ReadNative(IntPtr self,IntPtr bytes,uint count,IntPtr actual);
    static void Streaming()
    {
        // In-memory fixture larger than the window; no local staging. This is a managed/COM ABI smoke test, not Explorer integration.
        byte[] content=new byte[3*1048576+123];new Random(9471).NextBytes(content);
        int opened=0;using var stop=new CancellationTokenSource();
        // A fast MemoryStream can let one worker drain the entire queue before
        // the other starts. Gate the first two opens to exercise parallelism
        // deterministically, without relying on runner speed or arbitrary sleeps.
        using var initialReaders=new CountdownEvent(2);
        var entries=new MainForm.Entry[]{new("large.bin","/large.bin",false,content.Length)};
        using var session=new StreamingExport(entries,_=>{
            int number=Interlocked.Increment(ref opened);
            Check(number<=2,"unexpected reader reopen");
            initialReaders.Signal();
            Check(initialReaders.Wait(TimeSpan.FromSeconds(15),stop.Token),"two streaming workers did not reach the fixture gate");
            return new StreamingExport.Reader(new MemoryStream(content,false),null,()=>{});
        },2,1,stop.Token,(_,_)=>{},_=>{});
        Check(session.Capacity==2*1048576,"bounded window");
        var drop=Drop([new("large.bin",content.Length)],released:()=>true);
        Check(drop.SetAsyncMode(true)==0&&drop.StartOperation(IntPtr.Zero)==0,"stream start");drop.FinishDrag();
        string? streamError=null;
        var stream=new ShellReadStream(session,0,"large.bin",content.Length,drop,message=>streamError=message);
        IntPtr ptr=Marshal.AllocHGlobal(4096),actual=Marshal.AllocHGlobal(8);IntPtr clone=IntPtr.Zero;
        try{
            Check(stream.Read(ptr,1,actual)==0&&Marshal.ReadInt32(actual)==1,"initial parallel window: "+streamError);
            Check(Volatile.Read(ref opened)==2,"two independent readers opened");
            Check(stream.Seek(2*1048576-100,0,IntPtr.Zero)==0,"seek across window");
            Check(stream.Read(ptr,4096,actual)==0&&Marshal.ReadInt32(actual)==4096,"cross-window read");
            byte[] copy=new byte[4096];Marshal.Copy(ptr,copy,0,copy.Length);Check(copy.AsSpan().SequenceEqual(content.AsSpan(2*1048576-100,4096)),"cross-window bytes");Check(Volatile.Read(ref opened)==2,"independent readers reused across windows");
            Check(stream.Seek(-17,2,IntPtr.Zero)==0&&stream.Clone(out clone)==0&&clone!=IntPtr.Zero,"clone");
            Check(stream.Seek(0,0,IntPtr.Zero)==0,"original position");
            var nativeRead=Marshal.GetDelegateForFunctionPointer<ReadNative>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(clone),3*IntPtr.Size));
            Check(nativeRead(clone,ptr,4096,actual)==1&&Marshal.ReadInt32(actual)==17,"native clone EOF S_FALSE");
            Marshal.Copy(ptr,copy,0,17);Check(copy.AsSpan(0,17).SequenceEqual(content.AsSpan(content.Length-17)),"clone bytes");
            Check(stream.Stat(out var stat,1)==0&&stat.cbSize==content.Length&&stat.pwcsName is null,"stat NONAME");
            Check(stream.Stat(out var namedStat,0)==0&&namedStat.pwcsName=="large.bin","stat DEFAULT");
            Check(stream.Seek(-1,0,IntPtr.Zero)<0&&stream.Write(ptr,1,actual)<0,"invalid seek/write");
            Check(stream.Seek(content.Length-1,0,IntPtr.Zero)==0,"seek into cached final window");
            stop.Cancel();Check(stream.Read(ptr,1,actual)<0,"cancellation on cache hit");
            Check(drop.EndOperation(0,IntPtr.Zero,1)==0&&stream.Read(ptr,1,actual)<0,"read after end");
        }finally{if(clone!=IntPtr.Zero)Marshal.Release(clone);Marshal.FreeHGlobal(ptr);Marshal.FreeHGlobal(actual);}
        Reject<IOException>(()=>TransferBudget.CheckStreamingSelection([4097]));TransferBudget.CheckStreamingSelection([4096]);
    }
    static void Adaptive()
    {
        var a=new AdaptivePolicy(12,true);Check(a.Limit==4,"start at four");a.Observe(1000,5,false);Check(a.Limit==6,"probe up");a.Observe(1000,5,false);Check(a.Limit==4,"no gain, revert");a.Observe(1,5,false);Check(a.Limit==4,"low rate is not failure");
        var manual=new AdaptivePolicy(12,false);manual.Observe(0,5,true);Check(manual.Limit==12,"fixed mode");
        var fail=new AdaptivePolicy(12,true);fail.Observe(0,1,true);Check(fail.Limit==2,"failure backoff");
        var q=new ChunkWork(2);Check(q.TryTake(out var first)&&first.Index==0&&first.Attempt==1,"first chunk");Check(q.TryTake(out var second)&&second.Index==1,"second chunk");q.Retry(first);q.Complete();Check(!q.Done&&q.TryTake(out var retried)&&retried.Index==0&&retried.Attempt==2,"requeue ownership");q.Complete();Check(q.Done&&!q.TryTake(out _),"exactly two completions");
    }
    static void HashCommands()
    {
        string digest=new('a',64);Check(ServerHash.Parse(digest+"  -\n").Length==32,"stdin digest");
        string path="/日本語 space.txt";Check(ServerHash.Command(path)=="sha256sum \""+path+"\"","direct command");Check(ServerHash.Parse(digest+" "+path+"\n",path).Length==32,"SFTPGo digest");Check(ServerHash.Parse(digest+"  "+path+"\n",path).Length==32,"GNU digest");
        string unusual="/a'$(echo BAD)%!`&.txt";string command=ServerHash.Command(unusual);Check(!command.Contains(unusual)&&!command.Contains("BAD"),"no literal shell syntax from filename");Reject<IOException>(()=>ServerHash.Command("relative"));Reject<IOException>(()=>ServerHash.Command("/a\nb"));Reject<IOException>(()=>ServerHash.Parse(digest+"  /other",path));Reject<IOException>(()=>ServerHash.Parse(digest+"  -\nextra"));Reject<IOException>(()=>ServerHash.Parse(new string('z',64)+"  -"));
    }
    static string Row(string href,string size="7")=>$"<d:response><d:href>{href}</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>{size}</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";
    static string Listing(params string[] rows)=>"<d:multistatus xmlns:d=\"DAV:\">"+string.Concat(rows)+"</d:multistatus>";
    static void DavListings()
    {
        using(var server=new Fixture(_=>Listing(Row("/ok.txt"),Row("/bad%2Fname"),Row("http://example.invalid/outside"),Row("/a/b"))))using(var dav=server.Open()){var list=dav.List("/").Entries;Check(list.Count==1&&list[0].Name=="ok.txt","foreign/encoded path accepted");}
        using(var server=new Fixture(_=>"<!DOCTYPE x [<!ENTITY e 'fixture'>]><x>&e;</x>"))using(var dav=server.Open())Reject<System.Xml.XmlException>(()=>dav.List("/"));
        using(var server=new Fixture(_=>Listing(Enumerable.Range(0,5).Select(i=>Row("/f"+i)).ToArray())))using(var dav=server.Open())Reject<IOException>(()=>dav.List("/"));
    }
    static void DavDownloads()
    {
        string p=Path.Combine(root,"dav.txt");using(var server=new Fixture(method=>method=="PROPFIND"?Listing(Row("/ok.txt")):"fixture"))using(var dav=server.Open())dav.Transfer(p,"/ok.txt",false,false,new TransferState(1),CancellationToken.None);
        Check(File.ReadAllText(p)=="fixture","download mismatch");
        string wrong=Path.Combine(root,"wrong.txt");using(var server=new Fixture(method=>method=="PROPFIND"?Listing(Row("/ok.txt")):"longer than expected"))using(var dav=server.Open())Reject<IOException>(()=>dav.Transfer(wrong,"/ok.txt",false,false,new TransferState(1),CancellationToken.None));
        Check(!File.Exists(wrong)&&!Directory.EnumerateFiles(root,"wrong.txt.*.part").Any(),"failed download committed");
    }
    // Only loopback, ephemeral port, fixed fixture responses, never uses real credentials.
    sealed class Fixture:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);readonly CancellationTokenSource stop=new();readonly Task worker;
        public Fixture(Func<string,string> body){listener.Start();worker=Task.Run(async()=>{while(!stop.IsCancellationRequested){using var client=await listener.AcceptTcpClientAsync(stop.Token);using var stream=client.GetStream();using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);var line=await reader.ReadLineAsync(timeout.Token);if(line==null)continue;string method=line.Split(' ')[0];int length=0;while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(timeout.Token))){if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);}if(length>0){if(length>65536)throw new IOException("fixture request too large");var request=new char[length];await reader.ReadBlockAsync(request.AsMemory(),timeout.Token);}byte[] payload=Encoding.UTF8.GetBytes(body(method));byte[] headers=Encoding.ASCII.GetBytes($"HTTP/1.1 {(method=="PROPFIND"?"207 Multi-Status":"200 OK")}\r\nContent-Length: {payload.Length}\r\nContent-Type: application/xml\r\nConnection: close\r\n\r\n");await stream.WriteAsync(headers,timeout.Token);await stream.WriteAsync(payload,timeout.Token);}});}
        public DavRemote Open()=>new(new("http","127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,"","","/"));
        public void Dispose(){stop.Cancel();listener.Stop();try{worker.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(stop.IsCancellationRequested){}finally{stop.Dispose();}}
    }
}
