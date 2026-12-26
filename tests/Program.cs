using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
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
        if(args.Length==2 && args[0]=="--resume-crash-fixture"){
            ResumeCrashChild(args[1]);
            return 0;
        }
        int seed=args.Length==0?9471:int.Parse(args[0]);
        root=Path.Combine(Path.GetTempPath(),"MS-SFTP-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        Console.WriteLine($"Seed={seed}; runtime={Environment.Version}; scratch={root}");
        try {
            File.WriteAllText(Path.Combine(root,"transfer-limits.json"),"""{"MinimumFreeBytes":0,"MaximumFileBytes":4096,"MaximumDirectoryEntries":4,"MaximumDragCacheBytes":8192}""");
            TransferBudget.Load(root);
            Test("bridge permission matrix",Bridge);
            Test("MTSG portable names, listing and certificate pin",MtsgPolicy);
            Test("cancellation operation identity",CancellationIdentity);
            Test("window snap layout and minimum sizes",WindowSnapping);
            Test("tray close and cooperative exit policy",TrayPolicy);
            Test("theme preference and high contrast resolution",ThemePreferences);
            Test("filename and Unicode",Names);
            Test("long-path Internet zone and unsafe names",DownloadSecurity);
            Test("security boundary policies",SecurityBoundaries);
            Test("embedded resources and four locales",Resources);
            Test("DPAPI isolated round trip",Credentials);
            Test("saved profiles and independent advanced settings",SavedProfiles);
            Test("inactive SFTP port and active port validation",OptionalPorts);
            Test("persistent independent dialog directories",DialogDirectories);
            Test("SFTP private key authentication policy",PrivateKeys);
            Test("explicit proxy routing and credential isolation",ProxyRouting);
            Test("budget and unknown lengths",Budget);
            Test("concurrent capacity leases and archive cap",Reservations);
            Test("cache active reader and release",Cache);
            Test("safe move handle and cancellation",Move);
            Test("traffic payload accounting",Traffic);
            Test("transfer phases, events and snapshots",TransferEvents);
            Test("retry classification and commit boundary",FailurePolicy);
            Test("SFTP control read reconnect and no retry on unsafe failures",ControlReadRecovery);
            Test("persistent download checkpoint and chunk ownership",Resume);
            Test("resume after terminated process",ResumeCrash);
            Test("invalid resume header preserves files",ResumeInvalidHeader);
            Test("chunk retries and resumed ownership",ChunkOwnership);
            Test("bounded recursive folder plan",Folders);
            Test("adaptive policy and retry ownership",Adaptive);
            Test("independent endpoint pins and adaptive routing",Endpoints);
            Test("source address inventory, prefix grouping and bounded TCP probes",NetworkDiagnostics);
            Test("MOTW and stable identity",FileOperationTests);
            Test("small file batching boundaries",SmallBatchTests);
            Test("small file shared queue and cancellation",SmallQueueTests);
            Test("packed extraction MOTW and cleanup",PackedExtraction);
            Test("client TAR writer retains complete archive",PackedUploadArchive);
            Test("pinned MOTW and no-overwrite handle commit",PinnedCommit);
            Test("native handle rename across directories and explicit overwrite",HandleRename);
            Test("server hash command and strict response parsing",HashCommands);
            Test("verification fallback only on unavailable digest",VerificationStrategies);
            Test("WebDAV loopback valid and hostile listings",DavListings);
            Test("HTTP direct URL, range, resume and hostile replies",HttpDirectTests);
            Test("CLI help, strict flags, credentials and HTTP transfer",CliTests);
            Test("Quick Look bounded text and static image formats",QuickLookTests);
            Test("Quick Look media signatures, byte ranges and bounded reads",QuickLookMediaTests);
            Test("WebDAV loopback bounded downloads",DavDownloads);
            Test("WebDAV PUT and MOVE loopback",DavUpload);
            Test("WebDAV diagnostics and upload pacing",DavDiagnostics);
        } finally { try { Directory.Delete(root,true); } catch(Exception e){failed++;Console.WriteLine("FAIL scratch cleanup: "+e.Message);} }
        Console.WriteLine($"{passed} passed, {failed} failed");return failed==0?0:1;
    }
    static void MtsgPolicy()
    {
        Check(MtsgRemote.ValidName("Album 01.wav"),"portable MTSG file");
        Check(MtsgRemote.FileRoute("/Album 01.wav")=="/v1/files/Album%2001.wav","escaped API path");
        foreach(var bad in new[]{"../x","/x","x/y","CON.txt","COM0.bin","LPT9","x.","x ","a%2fb","日本語"})
            Check(!MtsgRemote.ValidName(bad),"unsafe MTSG name");
        Reject<IOException>(()=>MtsgRemote.FileRoute("/folder/test"));
        Reject<ArgumentException>(()=>MtsgRemote.Hex32("short"));
        var rows=MtsgRemote.ParseListing(Encoding.UTF8.GetBytes("""[{"name":"test.bin","size":1,"modified":"2026-12-26T00:00:00Z"}]"""));
        Check(rows.Count==1&&rows[0].Path=="/test.bin"&&rows[0].Size==1&&!rows[0].Directory,"flat metadata");
        Reject<IOException>(()=>MtsgRemote.ParseListing(Encoding.UTF8.GetBytes("""[{"name":"x","size":0,"modified":""},{"name":"X","size":0,"modified":""}]""")));
        Reject<IOException>(()=>MtsgRemote.ParseListing(Encoding.UTF8.GetBytes("""[{"name":"x","size":-1,"modified":""}]""")));
        Reject<IOException>(()=>MtsgRemote.ParseListing(new byte[(2<<20)+1]));
        using var key=System.Security.Cryptography.ECDsa.Create();
        var req=new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=MTSG fixture",key,System.Security.Cryptography.HashAlgorithmName.SHA256);
        var now=DateTimeOffset.UtcNow;
        using var cert=req.CreateSelfSigned(now.AddMinutes(-5),now.AddMinutes(5));
        var pin=System.Security.Cryptography.SHA256.HashData(cert.RawData);
        Check(MtsgRemote.PinMatches(cert,pin,now.UtcDateTime),"exact MTSG DER pin");
        Check(!MtsgRemote.PinMatches(cert,new byte[32],now.UtcDateTime),"wrong pin");
        Check(!MtsgRemote.PinMatches(cert,pin,now.AddDays(1).UtcDateTime),"expired pin");
        Check(!MtsgRemote.PinMatches(null,pin,now.UtcDateTime),"missing certificate");
        Reject<ArgumentException>(()=>new MtsgRemote(new LoginProfile("mtsg","example.invalid",443,"bad","bad","")));
    }
    static void SecurityBoundaries()
    {
        Check(SecurityHardening.ValidInternetZone("[ZoneTransfer]\r\nZoneId=3\r\n"),"valid zone");
        Check(SecurityHardening.ValidInternetZone("[ZoneTransfer]\nZoneId=4"),"restricted zone");
        Check(!SecurityHardening.ValidInternetZone("[ZoneTransfer]\nZoneId=0\n[Other]\nZoneId=3"),"wrong section");
        Check(!SecurityHardening.ValidInternetZone("[ZoneTransfer]\nZoneId=3\nZoneId=3"),"duplicate key");
        Reject<IOException>(()=>SafeMove.RequireLocalDisk(@"\\server\share\file"));
        Reject<IOException>(()=>SafeMove.RequireLocalDisk(@"\\?\UNC\server\share\file"));
        Reject<NotSupportedException>(()=>RemoteConnection.Create(new LoginProfile("smb","example.invalid",445,"","","share")));
        foreach(string bad in new[]{"127.0.0.1","10.1.2.3","169.254.1.2","192.168.1.1","100.64.1.1","::1","fe80::1","fc00::1","::ffff:127.0.0.1"})
            Check(!HttpDirectDownload.PublicAddress(IPAddress.Parse(bad)),"private: "+bad);
        foreach(string good in new[]{"8.8.8.8","2606:4700::1"})
            Check(HttpDirectDownload.PublicAddress(IPAddress.Parse(good)),"public: "+good);
    }
    static void TrayPolicy()
    {
        var user=CloseReason.UserClosing;
        Check(TrayLifecycle.OnClose(user,false,false,false)==TrayCloseAction.Hide,"idle close hides");
        Check(TrayLifecycle.OnClose(user,false,true,false)==TrayCloseAction.Hide,"busy close hides without cancelling");
        Check(TrayLifecycle.OnClose(user,false,false,true)==TrayCloseAction.Wait,"modal/OLE close waits");
        Check(TrayLifecycle.OnClose(user,true,true,false)==TrayCloseAction.Wait,"explicit exit waits for I/O");
        Check(TrayLifecycle.OnClose(user,true,false,true)==TrayCloseAction.Wait,"explicit exit waits for modal/OLE");
        Check(TrayLifecycle.OnClose(user,true,false,false)==TrayCloseAction.Exit,"explicit idle exit");
        Check(!TrayLifecycle.CanFinishExit(false,false,false),"no unsolicited exit");
        Check(!TrayLifecycle.CanFinishExit(true,true,false),"pending work blocks exit");
        Check(TrayLifecycle.CanFinishExit(true,false,false),"exit after cleanup");
        foreach(var reason in new[]{CloseReason.WindowsShutDown,CloseReason.ApplicationExitCall,CloseReason.TaskManagerClosing})
            Check(TrayLifecycle.OnClose(reason,false,true,true)==TrayCloseAction.Exit,"external shutdown is not hidden");
    }
    static void FailurePolicy()
    {
        Check(TransferFailure.Classify(new TimeoutException())==TransferFailureKind.Timeout,"timeout");
        Check(TransferFailure.Classify(new UnauthorizedAccessException())==TransferFailureKind.AccessDenied,"access");
        Check(TransferFailure.Classify(new OperationCanceledException())==TransferFailureKind.Cancelled,"cancel");
        Check(TransferFailure.Classify(new IOException())==TransferFailureKind.Io,"local I/O");
        Check(!TransferRecovery.CanRetry(new IOException(),1,CancellationToken.None),"no arbitrary I/O retry");
        Check(TransferRecovery.CanRetry(new TimeoutException(),1,CancellationToken.None),"retry timeout");
        Check(!TransferRecovery.CanRetry(new TimeoutException(),TransferRecovery.Attempts,CancellationToken.None),"attempt limit");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        Check(!TransferRecovery.CanRetry(new TimeoutException(),1,cancelled.Token),"no retry after cancellation");
        var boundary=new CommitBoundary();
        Reject<OperationCanceledException>(()=>boundary.Begin(cancelled.Token));
        Check(!boundary.Started&&!boundary.Uncertain,"cancel before commit");
        boundary.Begin(CancellationToken.None);
        Check(boundary.Uncertain,"unconfirmed commit");
        Reject<InvalidOperationException>(()=>boundary.Begin(CancellationToken.None));
        boundary.Confirm();Check(boundary.Confirmed&&!boundary.Uncertain,"confirmed commit");
        Reject<InvalidOperationException>(()=>boundary.Confirm());
        Reject<ArgumentOutOfRangeException>(()=>SmallFileScheduler.RunAsync(1,0,CancellationToken.None,(_,_,_)=>Task.CompletedTask).GetAwaiter().GetResult());
    }
    static void ControlReadRecovery()
    {
        var closed=new InvalidOperationException("The session is not open."){Source="Renci.SshNet"};
        Check(TransferFailure.Classify(closed)==TransferFailureKind.Connection,"SSH.NET closed subsystem classified");
        Check(!TransferRecovery.Transient(new InvalidOperationException("The session is not open.")),"not an arbitrary local invalid operation");
        Check(!TransferRecovery.Transient(new InvalidOperationException("Other failure"){Source="Renci.SshNet"}),"not arbitrary SSH.NET error");
        var state=new TransferState(1);
        int calls=0,reset=0;
        int result=TransferRecovery.ReadOnly(()=>{if(++calls==1)throw closed;return 42;},()=>reset++,state,CancellationToken.None);
        Check(result==42&&calls==2&&reset==1&&state.RetryAttempts==1,"read-only operation retries with a new connection");
        Reject<HostKeyException>(()=>TransferRecovery.ReadOnly<int>(()=>throw new HostKeyException("new","old",new IOException()),()=>reset++,state,CancellationToken.None));
        Reject<IOException>(()=>TransferRecovery.ReadOnly<int>(()=>throw new IOException("changed source"),()=>reset++,state,CancellationToken.None));
        using var cancel=new CancellationTokenSource();
        Reject<OperationCanceledException>(()=>TransferRecovery.ReadOnly<int>(()=>{cancel.Cancel();throw new OperationCanceledException(cancel.Token);},()=>reset++,state,cancel.Token));
        Check(reset==1,"no retry on host key, changed source or cancel");
    }
    static void TransferEvents()
    {
        var state=new TransferState(2,true);
        Check(state.Snapshot().Phase.Phase==TransferPhase.Preparing,"initial phase");
        state.SetPhase(TransferPhase.Uploading);
        state.SetPhase(TransferPhase.Uploading);
        state.Report("retry",TransferEventKind.Retry);
        Check(state.TryReadEvent(out var first)&&first!.Kind==TransferEventKind.PhaseChanged&&first.Sequence==1,"phase event");
        Check(state.TryReadEvent(out var second)&&second!.Kind==TransferEventKind.Retry&&second.Sequence==2&&second.Phase.Phase==TransferPhase.Uploading,"message event");
        Check(!state.TryReadEvent(out _),"duplicate phase suppressed");
        Interlocked.Exchange(ref state.Total,100);
        Interlocked.Exchange(ref state.Completed,40);
        Interlocked.Exchange(ref state.Workers[0].InFlight,10);
        Interlocked.Exchange(ref state.VerificationBytes,7);
        var snapshot=state.Snapshot();
        Check(snapshot.Total==100&&snapshot.Completed==40&&snapshot.InFlight==10&&snapshot.VerificationBytes==7,"snapshot counters");
        Parallel.For(0,200,i=>state.Report(i.ToString()));
        long last=2;int count=0;
        while(state.TryReadEvent(out var item)){Check(item!=null&&item.Sequence==++last,"ordered events");count++;}
        Check(count==200,"all events delivered");
        state.SetPhase(TransferPhase.Incomplete,"test.part");
        Check(state.Phase.Label.EndsWith("test.part",StringComparison.Ordinal),"detail preserved");
    }
    static void SmallQueueTests()
    {
        using var slowStarted=new ManualResetEventSlim();
        using var releaseSlow=new ManualResetEventSlim();
        using var thirdStarted=new ManualResetEventSlim();
        var seen=new System.Collections.Concurrent.ConcurrentDictionary<int,int>();
        var task=SmallFileScheduler.RunAsync(4,2,CancellationToken.None,async (slot,item,ct)=>{
            seen.AddOrUpdate(item,1,(_,n)=>n+1);
            if(item==0){slowStarted.Set();Check(releaseSlow.Wait(TimeSpan.FromSeconds(10),ct),"release slow");}
            if(item==2)thirdStarted.Set();
            await Task.Yield();
        });
        Check(slowStarted.Wait(TimeSpan.FromSeconds(10)),"slow start");
        try{Check(thirdStarted.Wait(TimeSpan.FromSeconds(10)),"free worker did not take next item");}
        finally{releaseSlow.Set();}
        task.GetAwaiter().GetResult();
        Check(seen.Count==4&&seen.Values.All(n=>n==1),"unique work ownership");
        var seenFailed=new System.Collections.Concurrent.ConcurrentBag<int>();
        Reject<IOException>(()=>SmallFileScheduler.RunAsync(5,1,CancellationToken.None,(slot,item,ct)=>{
            seenFailed.Add(item);
            if(item==1)throw new IOException("fixture failure");
            return Task.CompletedTask;
        }).GetAwaiter().GetResult());
        Check(seenFailed.Count==2&&!seenFailed.Contains(2),"failure must stop queue");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        Reject<OperationCanceledException>(()=>SmallFileScheduler.RunAsync(4,2,cancelled.Token,(slot,item,ct)=>Task.CompletedTask).GetAwaiter().GetResult());
    }
    static void SmallBatchTests()
    {
        MainForm.Job[] jobs=[new("a","/a",Size:1),new("b","/b",Size:0),
            new("dir","/dir",Directory:true),new("big","/big",Size:1000),new("unknown","/unknown")];
        Check(MainForm.SmallBatchCount(jobs,0,8,100)==2,"directory is a barrier");
        Check(MainForm.SmallBatchCount(jobs,0,1,100)==1,"worker cap");
        Check(MainForm.SmallBatchCount(jobs,3,8,100)==0,"large file");
        Check(MainForm.SmallBatchCount(jobs,4,8,100)==0,"unknown file");
        Check(MainForm.SmallBatchConcurrency(20,64,false)==4,"WebDAV cap");
        Check(MainForm.SmallBatchConcurrency(20,64,true)==8,"SFTP cap");
        Check(MainForm.SmallBatchConcurrency(2,1,false)==1&&MainForm.SmallBatchConcurrency(0,8,false)==0,"requested and item bounds");
    }
    static void FileOperationTests()
    {
        string src=Path.Combine(root,"motw-source.txt"),dst=Path.Combine(root,"motw-copy.txt");
        File.WriteAllText(src,"content");File.WriteAllText(dst,"content");
        var state=new TransferState(1);
        SecurityHardening.MarkDownload(src,state);
        Check(!state.TryReadEvent(out _),"NTFS fixture must support MOTW");
        SecurityHardening.PreserveZone(src,dst,CancellationToken.None);
        SecurityHardening.RequireInternetZone(dst);
        SafeMove.Identity before;using(var h=SafeMove.OpenManagement(src,false,false))before=SafeMove.Identify(h);
        string renamed=Path.Combine(root,"motw-renamed.txt");
        using(var h=SafeMove.OpenManagement(src,false,true)){Check(SafeMove.Identify(h)==before,"stable identity");SafeMove.RenameManagement(h,renamed);}
        Check(!File.Exists(src)&&File.Exists(renamed),"handle rename");
        using(var h=SafeMove.OpenManagement(renamed,false,true))SafeMove.DeleteManagement(h);
        Check(!File.Exists(renamed),"handle delete");
        using var a=new MemoryStream([1,2]);using var b=new MemoryStream();
        Reject<IOException>(()=>FileOperationSecurity.CopyExact(a,b,1,CancellationToken.None));
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        Reject<OperationCanceledException>(()=>FileOperationSecurity.CopyExact(new MemoryStream([1]),new MemoryStream(),1,cancelled.Token));
        Reject<IOException>(()=>MainForm.CheckPaneBudget([new("long",new string('x',4097),false,0)]));
    }
    static void PackedUploadArchive()
    {
        string limitsFile=Path.Combine(root,"transfer-limits.json"),previous=File.ReadAllText(limitsFile);
        string source=Path.Combine(root,"packed-upload"),archive=Path.Combine(root,"upload-fixture.tar");
        Directory.CreateDirectory(source);string file=Path.Combine(source,"fixture.txt");File.WriteAllText(file,"fixture");
        FolderTransfer.Item[] plan=[new(source,"/src",true),new(file,"/src/fixture.txt",false,7)];
        try{
            File.WriteAllText(limitsFile,previous.Replace("4096","65536"));TransferBudget.Load(root);
            PackedTransfer.CreateUploadArchive(plan,archive,CancellationToken.None);
            Check(File.Exists(archive),"completed TAR was deleted");
            using var input=File.OpenRead(archive);using var tar=new System.Formats.Tar.TarReader(input);
            var entry=tar.GetNextEntry();Check(entry?.Name=="data/fixture.txt"&&entry.Length==7,"payload missing");
            using(var reader=new StreamReader(entry!.DataStream!,leaveOpen:true))Check(reader.ReadToEnd()=="fixture","payload bytes");
            Check(tar.GetNextEntry()?.Name=="manifest.json","manifest missing");
            Check(tar.GetNextEntry()==null,"unexpected trailing entry");
            Check(TransferBudget.ReservedBytes==0,"archive reservation leaked");
        }finally{File.WriteAllText(limitsFile,previous);TransferBudget.Load(root);}
    }
    static void PinnedCommit()
    {
        string temp=Path.Combine(root,"pinned.part"),final=Path.Combine(root,"pinned.txt");
        using(var data=SafeMove.OpenResumeFile(temp,true)){
            data.Write(Encoding.UTF8.GetBytes("fixture"));data.Flush(true);
            using var zone=SecurityHardening.MarkPinnedDownload(temp,data);
            File.WriteAllText(final,"occupied");
            try{
                SafeMove.RenameManagement(data.SafeFileHandle,final);
                throw new Exception("No-overwrite rename unexpectedly succeeded");
            }catch(System.ComponentModel.Win32Exception ex){
                Check(ex.NativeErrorCode is 80 or 183,"Expected an existing-file collision, got "+ex.NativeErrorCode);
            }
            Check(File.ReadAllText(final)=="occupied","overwrote destination");
            File.Delete(final);
            SafeMove.RenameManagement(data.SafeFileHandle,final);
        }
        Check(!File.Exists(temp)&&File.ReadAllText(final)=="fixture","wrong object committed");
        SecurityHardening.RequireInternetZone(final);
    }
    static void HandleRename()
    {
        string left=Path.Combine(root,"native-rename-left"),right=Path.Combine(root,"native-rename-right");
        Directory.CreateDirectory(left);Directory.CreateDirectory(right);
        string source=Path.Combine(left,"source.txt"),target=Path.Combine(right,"目標.txt");
        File.WriteAllText(source,"new data");File.WriteAllText(target,"old data");
        SecurityHardening.MarkDownload(source,new TransferState(1));
        SafeMove.Identity before;
        using(var h=SafeMove.OpenManagement(source,false,true)){
            before=SafeMove.Identify(h);
            try{
                SafeMove.RenameManagement(h,target);
                throw new Exception("Cross-directory no-overwrite rename unexpectedly succeeded");
            }catch(System.ComponentModel.Win32Exception ex){
                Check(ex.NativeErrorCode is 80 or 183,"Expected cross-directory collision, got "+ex.NativeErrorCode);
            }
            Check(File.ReadAllText(target)=="old data","destination changed before overwrite");
            SafeMove.RenameManagement(h,target,true);
            var after=SafeMove.Identify(h);
            Check(after.Volume==before.Volume&&after.Index==before.Index&&after.Size==before.Size,"source object identity changed");
        }
        Check(!File.Exists(source)&&File.ReadAllText(target)=="new data","cross-directory overwrite failed");
        SecurityHardening.RequireInternetZone(target);
    }
    static void PackedExtraction()
    {
        string archive=Path.Combine(root,"fixture.tar");
        byte[] content=Encoding.UTF8.GetBytes("fixture");
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
        void Make(string digest){
            using var file=new FileStream(archive,FileMode.Create,FileAccess.Write);
            using var tar=new System.Formats.Tar.TarWriter(file,System.Formats.Tar.TarEntryFormat.Pax);
            using var data=new MemoryStream(content);
            tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile,"data/test.txt"){DataStream=data});
            using var manifest=new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[]{new PackedTransfer.ManifestItem("test.txt",content.Length,digest)}));
            tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile,"manifest.json"){DataStream=manifest});
        }
        string dest=Path.Combine(root,"packed-dest"),stage=Path.Combine(root,"packed-stage");
        FolderTransfer.Item[] plan=[new(dest,"/remote",true),new(Path.Combine(dest,"test.txt"),"/remote/test.txt",false,content.Length)];
        string Digest()=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive)));
        Make(new string('0',64));
        Reject<IOException>(()=>PackedTransfer.ExtractDownload(archive,stage,dest,plan,Digest(),CancellationToken.None));
        Check(!Directory.Exists(stage)&&!Directory.Exists(dest),"failed staging cleanup");
        Make(hash);var state=new TransferState(1);
        PackedTransfer.ExtractDownload(archive,stage,dest,plan,Digest(),CancellationToken.None,state);
        Check(File.ReadAllText(Path.Combine(dest,"test.txt"))=="fixture","packed content");
        SecurityHardening.RequireInternetZone(Path.Combine(dest,"test.txt"));
        Check(!state.TryReadEvent(out _),"packed MOTW warning");
    }
    static void Endpoints(){
        var s=new ServerSettings("v6.example.com",22,"user","password","pin",SecondaryHost:"v4.example.com",SecondaryPort:2222,SecondaryFingerprint:"secondary-pin");
        Check(s.Endpoint(0).Host==s.Host&&s.Endpoint(0).Fingerprint==s.Fingerprint,"primary pin");
        Check(s.Endpoint(1).Host==s.SecondaryHost&&s.Endpoint(1).Port==2222,"secondary address");
        Check(s.Endpoint(1).Fingerprint=="secondary-pin"&&!s.Endpoint(1).Multi,"independent secondary pin");
        Check((s with {SecondaryFingerprint=""}).Endpoint(1).Fingerprint=="","missing secondary pin never inherits primary");
        Check((s with {SecondaryHost=""}).Endpoint(1).Host==s.Host,"single endpoint");

        var routes=new EndpointRouting(true);
        using(var p=routes.Acquire(timestamp:100)){
            Check(p.Index==0,"primary initial probe");
            using var q=routes.Acquire(timestamp:100);
            Check(q.Index==1,"other endpoint initial probe");
            p.Success(4194304,1,100);q.Success(1048576,1,100);
        }
        var leases=Enumerable.Range(0,8).Select(_=>routes.Acquire(timestamp:101)).ToArray();
        Check(leases.Count(l=>l.Index==0)>=5&&leases.Any(l=>l.Index==1),"weighted distribution rather than fixed halves");
        foreach(var l in leases)l.Dispose();
        using(var p=routes.Acquire(timestamp:102)){
            Check(p.Index==0,"faster endpoint");
            p.Failure(102);
        }
        using(var q=routes.Acquire(preferred:0,avoid:0,timestamp:103)){
            Check(q.Index==1,"failure cooldown and retry alternate");
            q.Success(1048576,1,103);
        }
        using(var q=routes.Acquire(preferred:0,timestamp:104))
            Check(q.Index==1,"cooldown applies across workers");
        using(var p=routes.Acquire(preferred:1,timestamp:30103)){
            Check(p.Index==0,"idle path is periodically retested");
            p.Success(4194304,1,30103);
        }
        using(var q=routes.Acquire(timestamp:30104)){Check(q.Index==1,"second idle probe");q.Success(1048576,1,30104);}
        using(var p=routes.Acquire(timestamp:30105))p.Dispose(); // reset/cancel must not reduce health
        using(var p=routes.Acquire(timestamp:30106))Check(p.Index==0,"cancellation does not disable route");
        var single=new EndpointRouting(false);
        using(var p=single.Acquire(timestamp:10)){Check(p.Index==0,"single endpoint");p.Failure(10);}
        using(var p=single.Acquire(avoid:0,timestamp:11))Check(p.Index==0,"all unavailable still allow bounded retry");

    }
    static void NetworkDiagnostics()
    {
        IPAddress a=IPAddress.Parse("240e:1234:5678:9abc::6383"),b=IPAddress.Parse("240e:1234:5678:9abc::a248");
        Check(SourceAddressPool.Candidate(a,DuplicateAddressDetectionState.Preferred,true),"preferred GUA");
        Check(!SourceAddressPool.Candidate(a,DuplicateAddressDetectionState.Deprecated,true),"deprecated excluded");
        Check(!SourceAddressPool.Candidate(a,DuplicateAddressDetectionState.Preferred,false),"down interface excluded");
        Check(!SourceAddressPool.Candidate(IPAddress.Parse("fe80::1%24"),DuplicateAddressDetectionState.Preferred,true),"link local excluded");
        Check(!SourceAddressPool.Candidate(IPAddress.Parse("169.254.1.1"),DuplicateAddressDetectionState.Preferred,true),"APIPA excluded");
        Check(SourceAddressPool.Candidate(IPAddress.Parse("fd00::1"),DuplicateAddressDetectionState.Preferred,true),"ULA candidate for explicit internal endpoint");
        Check(SourceAddressPool.PrefixGroup(a,64)==SourceAddressPool.PrefixGroup(b,128),"same /64 despite different reported prefix length");
        Check(SourceAddressPool.PrefixGroup(a,64)!=SourceAddressPool.PrefixGroup(IPAddress.Parse("240e:1234:5678:9abd::1"),64),"different groups");
        var p=new ServerSettings("example.test",2022,"me","secret","pin",SecondaryHost:"other.test",SecondaryFingerprint:"pin2");
        Check(SourceAddressPool.Targets(p).Length==2,"two pinned direct targets");
        Check(SourceAddressPool.Targets(p with{Proxy=new ProxySettings("socks5","proxy.test",1080,"","")}).Length==0,"proxy never bypassed");
        Check(SourceAddressPool.Targets(p with{Fingerprint=""}).Length==0,"no untrusted GUI target");
        SourceAddressPool.Address Row(string ip,int family,bool usable=true)=>new("fixture",24,ip,family,128,"group"+ip,"fixture","Preferred","RouterAdvertisement","Random",true,usable,[]);
        var rows=Enumerable.Range(1,40).Select(i=>Row("2001:db8::"+i,6)).Prepend(Row("192.0.2.2",4)).Append(Row("fe80::1",6,false)).ToArray();
        var targets=new SourceAddressPool.Destination[]{
            new(new("P1","fixture",2022),IPAddress.Parse("2001:db8:1::1")),
            new(new("P2","fixture",2022),IPAddress.Parse("192.0.2.1"))};
        var plan=SourceAddressPool.Plan(new(rows,false,0),targets);
        Check(plan.Truncated&&plan.Probes.Length==SourceAddressPool.MaxProbes,"probe cap");
        var reduced=SourceAddressPool.Plan(new(rows,false,0),targets,SourceAddressPool.MaxProbes-targets.Length);
        Check(reduced.Truncated&&reduced.Probes.Length+targets.Length==SourceAddressPool.MaxProbes,"baseline and bound probes share cap");
        Check(plan.Probes.Any(x=>x.Source.Family==4)&&plan.Probes.Any(x=>x.Source.Family==6),"both families sampled");
        Check(plan.Probes.All(x=>x.Source.Candidate&&IPAddress.Parse(x.Source.IP).AddressFamily==x.Destination.IP.AddressFamily),"family and candidate guard");
        Check(CliProgram.ParseNetwork(["network"])==null,"inventory only");
        Check(CliProgram.ParseNetwork(["network","--host","[2001:db8::1]","--port","2022"])?.Port==2022,"explicit TCP target");
        Reject<CliProgram.Usage>(()=>CliProgram.ParseNetwork(["network","--port","2022"]));
        Reject<CliProgram.Usage>(()=>CliProgram.ParseNetwork(["network","--host","a.test","--proxy-kind","socks5"]));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var probe=new SourceAddressPool.Probe(Row("127.0.0.1",4),new(new("P1","fixture",port),IPAddress.Loopback));
        var result=SourceAddressPool.ProbeOne(probe,ct.Token).GetAwaiter().GetResult();
        Check(result.Status=="Connected"&&result.Milliseconds>=0&&result.LocalAddress=="127.0.0.1","bound local TCP socket");
        using var accepted=listener.AcceptTcpClientAsync(ct.Token).AsTask().GetAwaiter().GetResult();
        Check(!accepted.GetStream().DataAvailable,"no probe payload");
        var baseline=SourceAddressPool.ProbeDefault(probe.Destination,ct.Token).GetAwaiter().GetResult();
        Check(baseline.Status=="Connected"&&baseline.Source==""&&baseline.LocalAddress=="127.0.0.1","Windows automatic source");
        using var baselineAccepted=listener.AcceptTcpClientAsync(ct.Token).AsTask().GetAwaiter().GetResult();
        Check(!baselineAccepted.GetStream().DataAvailable,"no baseline payload");
    }

    static void Folders()
    {
        var local=Path.Combine(root,"destination");
        MainForm.Entry folder=new("album","/album",true,0,false);
        IEnumerable<MainForm.Entry> Children(string path)=>path=="/album"?
            [new("empty","/album/empty",true,0,false),new("song.wav","/album/song.wav",false,23)]:[];
        var plan=FolderTransfer.Plan([folder],local,"/",false,Children,CancellationToken.None,4);
        Check(plan.Count==3&&plan[0].Directory&&plan[1].Directory&&!plan[2].Directory,"parent first and empty folder");
        Check(plan[2].Local==Path.Combine(local,"album","song.wav")&&plan[2].Remote=="/album/song.wav","relative structure");
        var upload=FolderTransfer.Plan([new("album",Path.Combine(local,"album"),true,0)],local,"/music",true,
            _=>[new("song.wav",Path.Combine(local,"album","song.wav"),false,23)],CancellationToken.None,3);
        Check(upload[1].Remote=="/music/album/song.wav","upload relative structure");
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,Children,CancellationToken.None,2));
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,_=>[new("..","/album/..",true,0)],CancellationToken.None,4));
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,_=>[new("a","/elsewhere/a",false,1)],CancellationToken.None,4));
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,_=>[new("A","/album/A",false,1),new("a","/album/a",false,1)],CancellationToken.None,4));
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,_=>[new("link","/album/link",false,0,false)],CancellationToken.None,4));
        Reject<IOException>(()=>FolderTransfer.Plan([folder],local,"/",false,p=>[new("x",p+"/x",true,0)],CancellationToken.None,100));
        using var stop=new CancellationTokenSource();stop.Cancel();
        Reject<OperationCanceledException>(()=>FolderTransfer.Plan([folder],local,"/",false,Children,stop.Token,4));
        Check(!Directory.Exists(local),"planning has no destination side effects");
    }
    static byte[] CrashKey()=>System.Security.Cryptography.SHA256.HashData("MS-SFTP crash fixture"u8);
    static byte[] CrashPayload()=>Enumerable.Range(1,17).Select(i=>(byte)i).ToArray();

    // This child is deliberately terminated by the parent after the durable
    // checkpoint and an unrecorded partial write. No production server is used.
    static void ResumeCrashChild(string directory)
    {
        TransferBudget.Load(directory);
        using var resume=new DownloadResume(Path.Combine(directory,"crash-resume.bin"),CrashKey(),17,8);
        byte[] bytes=CrashPayload();
        RandomAccess.Write(resume.Data.SafeFileHandle,bytes.AsSpan(8,8),8);
        resume.Record(1);
        RandomAccess.Write(resume.Data.SafeFileHandle,bytes.AsSpan(0,3),0);
        RandomAccess.FlushToDisk(resume.Data.SafeFileHandle);
        Console.WriteLine("CHECKPOINT_READY");Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    static void ResumeCrash()
    {
        string executable=Environment.ProcessPath??throw new IOException("Process path unavailable");
        var start=new System.Diagnostics.ProcessStartInfo(executable){
            UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true
        };
        if(string.Equals(Path.GetFileNameWithoutExtension(executable),"dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--resume-crash-fixture");start.ArgumentList.Add(root);
        using var child=System.Diagnostics.Process.Start(start)??throw new IOException("Could not start fixture");
        try{
            string? ready=child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            Check(ready=="CHECKPOINT_READY","child reached durable checkpoint");
            child.Kill(entireProcessTree:true);
            Check(child.WaitForExit(10000),"fixture terminated");
        }finally{
            if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(10000);}
        }
        string partial,journal;
        byte[] expected=CrashPayload();
        using(var resumed=new DownloadResume(Path.Combine(root,"crash-resume.bin"),CrashKey(),17,8)){
            partial=resumed.Temp;journal=resumed.JournalPath;
            Check(resumed.Existing&&resumed.Completed.SetEquals([1L]),"only checkpointed chunk recovered");
            var work=new ChunkWork(3,resumed.Completed);
            while(work.TryTake(out var item)){
                int offset=checked((int)item.Index*8),length=Math.Min(8,17-offset);
                RandomAccess.Write(resumed.Data.SafeFileHandle,expected.AsSpan(offset,length),offset);
                resumed.Record(item.Index);work.Complete();
            }
            Check(work.Done,"all chunks completed");
            byte[] actual=new byte[17];resumed.Data.Position=0;resumed.Data.ReadExactly(actual);
            Check(System.Security.Cryptography.SHA256.HashData(actual).AsSpan().SequenceEqual(
                System.Security.Cryptography.SHA256.HashData(expected)),"recovered payload hash");
            resumed.Finish();
        }
        Check(!File.Exists(journal),"journal removed after finish");File.Delete(partial);
        Check(!File.Exists(Path.Combine(root,"crash-resume.bin")),"fixture never publishes destination");
    }

    static void ResumeInvalidHeader()
    {
        string destination=Path.Combine(root,"invalid-header.bin"),partial,journal;
        byte[] key=CrashKey();
        using(var resume=new DownloadResume(destination,key,17,8)){
            partial=resume.Temp;journal=resume.JournalPath;
            RandomAccess.Write(resume.Data.SafeFileHandle,new byte[]{42},0);
            resume.Record(0);
        }
        byte[] damaged=File.ReadAllBytes(journal);damaged[0]^=0xff;File.WriteAllBytes(journal,damaged);
        byte[] originalData=File.ReadAllBytes(partial);
        Reject<IOException>(()=>{using var invalid=new DownloadResume(destination,key,17,8);});
        Check(File.ReadAllBytes(journal).AsSpan().SequenceEqual(damaged),"invalid journal unchanged");
        Check(File.ReadAllBytes(partial).AsSpan().SequenceEqual(originalData),"partial unchanged");
        Check(!File.Exists(destination),"invalid resume never published");
        File.Delete(journal);File.Delete(partial);
    }

    static void ChunkOwnership()
    {
        for(int seed=0;seed<100;seed++){
            var random=new Random(seed);int count=random.Next(0,128);
            var prior=Enumerable.Range(0,count).Where(_=>random.Next(4)==0).Select(i=>(long)i).ToHashSet();
            var work=new ChunkWork(count,prior);
            var completed=new HashSet<long>(prior);
            while(work.TryTake(out var item)){
                Check(!completed.Contains(item.Index),"completed chunk dispatched again");
                if(item.Attempt==1&&item.Index%3==0){work.Retry(item);continue;}
                Check(item.Attempt is 1 or 2,"bounded retry");
                Check(completed.Add(item.Index),"duplicate completion");work.Complete();
            }
            Check(work.Done&&completed.Count==count,"all missing chunks complete");
        }
    }
    static void Resume()
    {
        string destination=Path.Combine(root,"resume.bin");
        var settings=new ServerSettings("example.test",22,"user","never-persist","SHA256:test");
        var time=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        byte[] key=DownloadResume.Identity(settings,destination,"/file",17,time,8);
        Check(key.AsSpan().SequenceEqual(DownloadResume.Identity(settings with {Password="different"},destination,"/file",17,time,8)),"password excluded");
        Check(!key.AsSpan().SequenceEqual(DownloadResume.Identity(settings,destination,"/file",17,time.AddSeconds(1),8)),"source identity");
        string journal,partial;
        using(var first=new DownloadResume(destination,key,17,8)){
            Check(!first.Existing&&first.Completed.Count==0,"fresh checkpoint");
            journal=first.JournalPath;partial=first.Temp;
            RandomAccess.Write(first.Data.SafeFileHandle,new byte[]{9},16);first.Record(2);
            Reject<System.ComponentModel.Win32Exception>(()=>{using var duplicate=new DownloadResume(destination,key,17,8);});
        }
        using(var torn=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.None))torn.Write(new byte[]{1,2,3});
        using(var second=new DownloadResume(destination,key,17,8)){
            Check(second.Existing&&second.Completed.SetEquals([2L]),"recover completed chunk; ignore torn tail");
            var bytes=new byte[1];Check(RandomAccess.Read(second.Data.SafeFileHandle,bytes,16)==1&&bytes[0]==9,"durable payload");
            var work=new ChunkWork(3,second.Completed);
            Check(work.TryTake(out var a)&&a.Index==0,"first missing");work.Complete();
            Check(work.TryTake(out var b)&&b.Index==1,"second missing");work.Complete();
            Check(work.Done&&!work.TryTake(out _),"skip prior chunk");
            second.Reset();Check(second.Completed.Count==0,"reset after invalid verification");
        }
        using(var third=new DownloadResume(destination,key,17,8)){
            Check(third.Completed.Count==0,"reset persisted");third.Record(0);
        }
        using(var corrupt=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.None)){
            Span<byte> invalid=stackalloc byte[8];BinaryPrimitives.WriteInt64LittleEndian(invalid,3);corrupt.Write(invalid);
        }
        Reject<IOException>(()=>{using var invalid=new DownloadResume(destination,key,17,8);});
        using(var restore=new FileStream(journal,FileMode.Open,FileAccess.Write,FileShare.None))restore.SetLength(40);
        using(var last=new DownloadResume(destination,key,17,8)){Check(last.Completed.SetEquals([0L]),"valid record retained");last.Finish();}
        Check(!File.Exists(journal),"journal cleanup");File.Delete(partial);
        Check(!DownloadResume.Supported(1_000_001),"bounded journal");
    }
    static void ThemePreferences()
    {
        string directory=Path.Combine(root,"theme-test");
        Check(AppTheme.ReadPreference(directory)=="system","missing theme defaults to system");
        foreach(string mode in new[]{"system","light","dark"}){
            AppTheme.SavePreference(directory,mode);
            Check(AppTheme.ReadPreference(directory)==mode,"theme round trip");
        }
        Check(AppTheme.Resolve("dark",false,false).Dark,"dark override");
        Check(!AppTheme.Resolve("light",true,false).Dark,"light override");
        Check(AppTheme.Resolve("system",true,false).Dark&&!AppTheme.Resolve("system",false,false).Dark,"system theme");
        Check(AppTheme.Resolve("dark",true,true).HighContrast&&!AppTheme.Resolve("dark",true,true).Dark,"high contrast priority");
        Reject<ArgumentException>(()=>AppTheme.SavePreference(directory,"invalid"));
        Check(AppTheme.ReadPreference(directory)=="dark","invalid setting did not overwrite");
        File.WriteAllText(Path.Combine(directory,"theme.txt"),"invalid");
        Check(AppTheme.ReadPreference(directory)=="system","invalid stored value fallback");
    }
    static void CancellationIdentity()
    {
        var scope=new CancellationScope();
        using var first=new CancellationTokenSource();using var second=new CancellationTokenSource();
        scope.Set(first);string? old=scope.Id;Check(old!=null,"first id");
        scope.Set(first);Check(scope.Id==old,"same source maintains id");
        scope.Set(second);string? current=scope.Id;
        Check(current!=null&&current!=old&&!scope.TryCancel(old)&&!second.IsCancellationRequested,"stale cancel cannot affect new operation");
        Check(!scope.TryCancel(null)&&scope.TryCancel(current)&&second.IsCancellationRequested&&!scope.TryCancel(current),"cancel once");
        scope.Set(null);Check(scope.Id==null&&!scope.TryCancel(current),"closed scope");
    }
    static void WindowSnapping()
    {
        var work=new System.Drawing.Rectangle(-1920,0,1920,1040);
        var a=new SnapLeaf(1,new System.Drawing.Size(330,220));
        var b=new SnapLeaf(2,new System.Drawing.Size(330,220));
        var c=new SnapLeaf(3,new System.Drawing.Size(330,220));
        var target=new System.Drawing.Rectangle(-1920,0,980,740);
        var dragged=new System.Drawing.Rectangle(-932,25,1000,740);
        var near=WindowSnapLayout.Near(dragged,target,18);
        Check(near.HasValue&&near.Value.Side==SnapSide.Right,"right edge and negative monitor coordinates");
        var two=WindowSnapLayout.Insert(a,target,b,dragged,SnapSide.Right,work)!;
        Check(two.Bounds.Count==2&&two.Bounds[1].Right==two.Bounds[2].Left&&two.Bounds[1].Height==two.Bounds[2].Height,"two adjoining windows");
        var three=WindowSnapLayout.Insert(two.Root,two.Area,c,new System.Drawing.Rectangle(-1920,745,1920,500),SnapSide.Bottom,work)!;
        Check(three.Bounds.Count==3&&three.Bounds[1].Bottom==three.Bounds[3].Top&&three.Bounds[2].Bottom==three.Bounds[3].Top,"third is full-width below the pair");
        Check(three.Bounds[1].Height<two.Bounds[1].Height&&three.Bounds[3].Width==three.Area.Width,"existing pair resized when monitor space runs out");
        Check(three.Bounds.Values.All(r=>work.Contains(r)&&r.Width>=330&&r.Height>=220),"minimum size and work area");
        long sum=three.Bounds.Values.Sum(r=>(long)r.Width*r.Height);Check(sum==(long)three.Area.Width*three.Area.Height,"no gaps or overlaps");
        Check(WindowSnapLayout.Near(new System.Drawing.Rectangle(-930,750,600,250),target,18)==null,"corner-only touch does not snap");
        Check(WindowSnapLayout.Insert(two.Root,two.Area,c,dragged,SnapSide.Right,new System.Drawing.Rectangle(0,0,900,400))==null,"insufficient minimum width");
        var d=new SnapLeaf(4,new System.Drawing.Size(330,220));
        var bottom=three.Bounds[3];
        var fourth=new System.Drawing.Rectangle(bottom.Right+25,bottom.Top,650,bottom.Height);
        var filled=WindowSnapLayout.FillLane(three.Root,three.Area,d,fourth,36,work);
        Check(filled.HasValue,"fourth fills bottom lane at strengthened distance");
        var four=filled!.Value.Plan;
        Check(four.Area==three.Area&&four.Bounds.Count==4,"fourth does not enlarge group");
        Check(four.Bounds[1].Right==four.Bounds[3].Right&&four.Bounds[2].Left==four.Bounds[4].Left,"2x2 columns align");
        Check(four.Bounds[3].Right==four.Bounds[4].Left&&four.Bounds[3].Top==four.Bounds[4].Top,"bottom row side-by-side");
        Check(four.Bounds.Values.Sum(r=>(long)r.Width*r.Height)==(long)four.Area.Width*four.Area.Height,"four fills area without gaps");
        var interior=new System.Drawing.Rectangle(bottom.Right-650,bottom.Top,650,bottom.Height);
        Check(WindowSnapLayout.FillLane(three.Root,three.Area,d,interior,36,work).HasValue,"fourth can be aligned inside outer half");
        var belowRight=new System.Drawing.Rectangle(bottom.Right-650,bottom.Bottom+25,650,250);
        Check(WindowSnapLayout.FillLane(three.Root,three.Area,d,belowRight,36,work).HasValue,"offset bottom drop fills an empty half");
        var belowCentre=new System.Drawing.Rectangle(bottom.Left+(bottom.Width-650)/2,bottom.Bottom+25,650,250);
        Check(WindowSnapLayout.FillLane(three.Root,three.Area,d,belowCentre,36,work)==null,"centred drop can create a new row");
        Check(WindowSnapLayout.Near(fourth,bottom,18)==null&&WindowSnapLayout.Near(fourth,bottom,36)!=null,"stronger magnet");
        var natural=WindowSnapLayout.NaturalSize(four.Root.Remove(4)!,_=>new System.Drawing.Size(650,500));
        Check(natural.Width==1300&&natural.Height==1000,"preferred sizes instead of expanded bounds");
        var restored=WindowSnapLayout.Fit(new System.Drawing.Rectangle(-1800,50,1920,800),new System.Drawing.Size(650,500),work);
        Check(restored.Size==new System.Drawing.Size(650,500)&&restored.Location==new System.Drawing.Point(-1800,50),"restore original size at current location");
        Check(three.Root.Remove(3) is SnapSplit&&three.Root.Remove(1) is SnapSplit,"detach collapses split");
        foreach(var side in Enum.GetValues<SnapSide>()){
            var plan=WindowSnapLayout.Insert(a,target,b,dragged,side,work)!;
            Check(plan.Bounds.Values.All(r=>work.Contains(r))&&!plan.Bounds[1].IntersectsWith(plan.Bounds[2]),"all sides");
        }
    }
    static void Bridge()
    {
        var expected=new Dictionary<string,string[]> { ["connection"]=["connect","chooseKey","disconnect","language","toggle","draftProtocol","selectProfile","forget","layout","downloadUrl","theme"], ["advanced"]=["advancedApply","advancedReset","networkDiscover","networkProbe"], ["url"]=["directDownload","cancel"], ["local"]=["manage","local","selection","nativeDrag","upload","download","preview"], ["remote"]=["manage","remote","selection","nativeDrag","upload","download","pickUpload","saveDownload","externalDrop","dropError","preview"], ["preview"]=["closePreview","mediaReady","mediaRejected"], ["transfer"]=["cancel","resetConnections","skipVerification"], ["logs"]=[] };
        var actions=expected.Values.SelectMany(x=>x).Append("ready").Append("unknown").Distinct();
        foreach(var pair in expected)foreach(var action in actions)Check(MainForm.AllowedAction(pair.Key,action)==(action=="ready"||pair.Value.Contains(action)),pair.Key+":"+action);
        Check(!MainForm.AllowedAction("unknown","download"),"unknown window");
    }
    static void DownloadSecurity()
    {
        Check(SecurityHardening.ExtendedPath(@"C:\test\a.txt")==@"\\?\C:\test\a.txt","local extended path");
        Check(SecurityHardening.ExtendedPath(@"\\server\share\a.txt")==@"\\?\UNC\server\share\a.txt","UNC extended path");
        Reject<IOException>(()=>SecurityHardening.CheckDownloadName("a\u202Etxt.exe"));
        string folder=Path.Combine(root,new string('a',90),new string('b',90),new string('c',60));
        Directory.CreateDirectory(folder);string path=Path.Combine(folder,"sample.part");
        File.WriteAllText(SecurityHardening.ExtendedPath(path),"fixture");
        SecurityHardening.MarkDownload(path,new TransferState(1));
        SecurityHardening.RequireInternetZone(path);
        Reject<IOException>(()=>SecurityHardening.MarkDownload(Path.Combine(folder,"missing.txt"),new TransferState(1)));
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
        foreach(string locale in new[]{"zh-TW","en-GB","ja-JP","ca-ES"}) { I18n.Set(root,locale); Check(I18n.T("MS SFTP v1.8.3.0 已啟動").Contains("1.8.3.0"),locale); }
        I18n.Set(root,"zh-TW");
    }
    static void SavedProfiles()
    {
        string dir=Path.Combine(root,"profiles");Directory.CreateDirectory(dir);
        var legacy=new LoginProfile("sftp","example.invalid",2022,"alice","fixture-secret","/",
            new ProxySettings("socks5","localhost",1080,"proxy","fixture-proxy-secret"),"other.invalid",2023);
        CredentialStore.Save(dir,legacy);
        var migrated=UserSettingsStore.Load(dir);
        Check(migrated.Profiles.Count==1&&migrated.Profiles[0].Profile.Password==legacy.Password,"legacy migration");
        Check(!File.Exists(Path.Combine(dir,"login.dpapi")),"legacy removed after migration");
        Check(migrated.Advanced.ProxyPassword=="fixture-proxy-secret"&&migrated.Profiles[0].Profile.Proxy!.Password=="","proxy secret separate");
        var alice=migrated.Profiles[0];
        var bob=UserSettingsStore.SaveLogin(dir,legacy with {User="bob",Password="bob-secret"});
        var other=UserSettingsStore.SaveLogin(dir,legacy with {Port=2024});
        Check(UserSettingsStore.Load(dir).Profiles.Count==3,"different user/port");
        var updated=UserSettingsStore.SaveLogin(dir,legacy with {Password="new-secret"});
        Check(updated.Id==alice.Id&&UserSettingsStore.Load(dir).Profiles.Count==3,"same primary updates");
        Check(!UserSettingsStore.SameLoginRoute(legacy,legacy with {SecondaryHost="changed.invalid"}),"secondary route cannot reuse secret");
        Check(!UserSettingsStore.SameLoginRoute(legacy,legacy with {SecondaryPort=22}),"active secondary port changes route");
        Check(UserSettingsStore.SameLoginRoute(legacy with {SecondaryHost="",SecondaryPort=2023},legacy with {SecondaryHost="",SecondaryPort=22}),"inactive secondary port is not part of route");
        Check(!UserSettingsStore.SameLoginRoute(legacy,legacy with {SecondaryHost=""}),"removing active secondary changes route");
        Check(!UserSettingsStore.SameLoginRoute(legacy,legacy with {Proxy=null}),"proxy route cannot reuse secret");
        Check(!UserSettingsStore.SameLoginRoute(legacy,legacy with {User="bob"}),"primary user cannot reuse secret");
        var advanced=migrated.Advanced with {SecondaryPort=2025};
        var options=new MainForm.Options(19,11,32,true,false,true,true,true,true);
        UserSettingsStore.SaveAdvanced(dir,advanced,options);
        var reopened=UserSettingsStore.Load(dir);
        Check(reopened.Advanced==advanced&&reopened.Options==options,"advanced persisted");
        Check(reopened.Profiles.Count==3,"saving advanced keeps logins");
        UserSettingsStore.Select(dir,bob.Id);
        Check(UserSettingsStore.Load(dir).LastId==bob.Id,"selection persisted");
        UserSettingsStore.Remove(dir,bob.Id);
        var remaining=UserSettingsStore.Load(dir);
        Check(remaining.Profiles.Count==2&&remaining.LastId==null&&remaining.Advanced==advanced&&remaining.Options==options,"delete only selected login");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir,"settings.dpapi"))).Contains("fixture-proxy-secret"),"encrypted proxy secret");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir,"settings.dpapi"))).Contains("new-secret"),"encrypted login secret");
        Reject<IOException>(()=>UserSettingsStore.Select(dir,Guid.NewGuid()));
    }
    static void DialogDirectories()
    {
        string dir=Path.Combine(root,"dialog-history"),up=Path.Combine(dir,"upload"),down=Path.Combine(dir,"download"),fallback=Path.Combine(dir,"fallback");
        Directory.CreateDirectory(up);Directory.CreateDirectory(down);Directory.CreateDirectory(fallback);
        var old=UserSettingsStore.Load(dir);
        // Simulate the 1.7.0.6 JSON shape, with no history properties at all.
        byte[] legacy=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {old.Schema,old.Profiles,old.LastId,old.Advanced,old.Options});
        File.WriteAllBytes(Path.Combine(dir,"settings.dpapi"),System.Security.Cryptography.ProtectedData.Protect(legacy,null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
        old=UserSettingsStore.Load(dir);
        Check(old.LastUploadDirectory==null&&old.LastDownloadDirectory==null,"old settings default to no history");
        var profile=UserSettingsStore.SaveLogin(dir,new("sftp","example.invalid",22,"alice","fixture","/"));
        var options=old.Options with {Down=16,Verify=true};
        UserSettingsStore.SaveAdvanced(dir,old.Advanced,options);
        UserSettingsStore.SaveDialogDirectory(dir,up,true);
        UserSettingsStore.SaveDialogDirectory(dir,down,false);
        var loaded=UserSettingsStore.Load(dir);
        Check(loaded.LastUploadDirectory==up&&loaded.LastDownloadDirectory==down,"independent persisted history");
        Check(loaded.Options==options&&loaded.LastId==profile.Id,"history preserves options and login");
        UserSettingsStore.SaveAdvanced(dir,old.Advanced,options with {Down=8});
        loaded=UserSettingsStore.Load(dir);
        Check(loaded.LastUploadDirectory==up&&loaded.LastDownloadDirectory==down,"saving options preserves history");
        Check(MainForm.PreferredDialogDirectory(down,fallback,_=>false)==down,"prefer previous directory");
        Check(MainForm.PreferredDialogDirectory(down,fallback,p=>p==down)==fallback,"exclude cache-like directory");
        Directory.Delete(down);
        Check(MainForm.PreferredDialogDirectory(down,fallback,_=>false)==fallback,"removed directory falls back");
        Check(MainForm.PreferredDialogDirectory("relative",fallback,_=>false)==fallback,"reject relative history");
        Check(MainForm.PreferredDialogDirectory(@"\\invalid.example\share",fallback,_=>false)==fallback,"UNC history not reopened");
        Check(MainForm.PreferredDialogDirectory(down,"",_=>false)==null,"use OS default if no valid candidate");
    }
    static void OptionalPorts()
    {
        using var empty=System.Text.Json.JsonDocument.Parse("{}");
        using var invalid=System.Text.Json.JsonDocument.Parse("{\"secondaryPort\":0}");
        using var valid=System.Text.Json.JsonDocument.Parse("{\"secondaryPort\":2022}");
        using var absent=System.Text.Json.JsonDocument.Parse("{\"secondaryPort\":null}");
        Check(MainForm.ReadSecondaryPort(empty.RootElement,"")==22,"inactive absent port");
        Check(MainForm.ReadSecondaryPort(invalid.RootElement,"")==22,"inactive invalid port ignored");
        Check(MainForm.ReadSecondaryPort(empty.RootElement,"host.invalid")==22,"active missing port defaults");
        Check(MainForm.ReadSecondaryPort(absent.RootElement,"host.invalid")==22,"active null port defaults");
        Check(MainForm.ReadSecondaryPort(valid.RootElement,"host.invalid")==2022,"active custom port retained");
        Reject<ArgumentException>(()=>MainForm.ReadSecondaryPort(invalid.RootElement,"host.invalid"));
    }
    static void Credentials()
    {
        var p=new LoginProfile("sftp","example.invalid",22,"test","fixture-only-password","/");CredentialStore.Save(root,p);
        Check(CredentialStore.Load(root)==p,"round trip");Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root,"login.dpapi"))).Contains(p.Password),"plaintext found");CredentialStore.Forget(root);Check(CredentialStore.Load(root)==null,"forget");
    }
    static void ProxyRouting()
    {
        var p=ProxySettings.Create("sftp","socks5","127.0.0.1",1080,"user","proxy-fixture-secret")!;
        Check(p.SshType==Renci.SshNet.ProxyTypes.Socks5,"SSH proxy type");
        var ssh=new ServerSettings("example.invalid",22,"test","server-secret","",p);
        var info=ssh.ProxyConnectionInfo();Check(info.ProxyType==Renci.SshNet.ProxyTypes.Socks5&&info.ProxyHost==p.Host&&info.ProxyPort==p.Port,"SSH connection configuration");
        Check(p.Web().Address!.Scheme=="socks5"&&!p.Web().IsBypassed(new Uri("http://localhost")),"DAV no local bypass");
        Check(ProxySettings.Create("sftp","direct","",0,"","")==null,"direct");
        Reject<ArgumentException>(()=>ProxySettings.Create("smb","socks5","localhost",1080,"",""));
        Reject<ArgumentException>(()=>ProxySettings.Create("sftp","http","http://localhost",1080,"",""));
        Reject<ArgumentException>(()=>ProxySettings.Create("sftp","http","localhost",0,"",""));
        Reject<ArgumentException>(()=>ProxySettings.Create("sftp","http","localhost",8080,"","secret"));
        Check(!ProxySettings.SameRoute(p,p with {Port=1081})&&!ProxySettings.SameRoute(p,null),"route binding");
        Check(!p.ToString().Contains(p.Password),"secret in display");
        var login=new LoginProfile("sftp","example.invalid",22,"test","server-secret","/",p);
        CredentialStore.Save(root,login);Check(CredentialStore.Load(root)==login,"proxy DPAPI roundtrip");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root,"login.dpapi"))).Contains(p.Password),"plaintext proxy secret");CredentialStore.Forget(root);
        // A fake forward HTTP proxy answers an otherwise unresolvable destination.
        // This checks real HttpClient routing; no external network or real credentials.
        using var fixture=new Fixture(_=>Listing(Row("/via-proxy.txt")));
        using var dav=new DavRemote(new("http","ms-sftp-test.invalid",80,"","","/",ProxySettings.Create("http","http","127.0.0.1",fixture.Port,"","")));
        var rows=dav.List("/").Entries;Check(rows.Count==1&&rows[0].Name=="via-proxy.txt","WebDAV proxy routing");
        Check(fixture.LastRequest?.StartsWith("PROPFIND http://ms-sftp-test.invalid/ ",StringComparison.Ordinal)==true,"HTTP absolute-form request");
    }
    static void Budget()
    {
        string p=Path.Combine(root,"budget.bin");Reject<IOException>(()=>TransferBudget.MaxForOutput(p,4097));
        using(var output=new TransferBudget.Output(p,-1)){output.Write(new byte[4096]);Reject<IOException>(()=>output.WriteByte(1));output.Complete();}
        Check(new FileInfo(p).Length==4096,"overflow written");Reject<IOException>(()=>TransferBudget.BoundedList(Enumerable.Range(0,5)));Reject<IOException>(()=>TransferBudget.ValidateLength(2,1));
    }
    static void Reservations()
    {
        Directory.CreateDirectory(TransferBudget.DragCachePath);
        string One(int n)=>Path.Combine(TransferBudget.DragCachePath,"reserved"+n);
        using(var first=TransferBudget.Reserve(One(1),4096)){
            using(var second=Task.Run(()=>TransferBudget.Reserve(One(2),4096)).GetAwaiter().GetResult()){
                Check(TransferBudget.ReservedBytes==8192,"shared reservation accounting");
                Reject<IOException>(()=>TransferBudget.Reserve(One(3),1));
            }
            Check(TransferBudget.ReservedBytes==4096,"release second");
        }
        Check(TransferBudget.ReservedBytes==0,"release first");
        string cancelled=Path.Combine(root,"unfinished-output");
        using(var output=new TransferBudget.Output(cancelled,16)){output.WriteByte(1);Check(TransferBudget.ReservedBytes==16,"output reservation");}
        Check(!File.Exists(cancelled)&&TransferBudget.ReservedBytes==0,"cancelled output cleanup");
        TransferBudget.CheckMaximum(PackedTransfer.MaxArchiveBytes,PackedTransfer.MaxArchiveBytes);
        Reject<IOException>(()=>TransferBudget.CheckMaximum(PackedTransfer.MaxArchiveBytes+1,PackedTransfer.MaxArchiveBytes));
    }
    static void PrivateKeys()
    {
        var settings=new ServerSettings("example.invalid",22,"test","", "pin");
        Check(settings.OpenKey()==null,"password mode");
        Reject<IOException>(()=>{using var bad=(settings with {KeyPath="relative"}).OpenKey();});
        Reject<IOException>(()=>{using var bad=(settings with {KeyPath=@"\\server\share\key"}).OpenKey();});
        using var rsa=System.Security.Cryptography.RSA.Create(2048);
        string path=Path.Combine(root,"fixture-key.pem");
        File.WriteAllText(path,rsa.ExportRSAPrivateKeyPem());
        try{
            using var key=(settings with {KeyPath=path}).OpenKey();
            Check(key!=null&&settings.SshInfo(key).AuthenticationMethods.Single() is Renci.SshNet.PrivateKeyAuthenticationMethod,"key authentication");
            var proxy=ProxySettings.Create("sftp","http","localhost",8080,"","");
            Check((settings with {Proxy=proxy}).SshInfo(key).ProxyType==Renci.SshNet.ProxyTypes.Http,"key proxy");
            var profile=new LoginProfile("sftp","example.invalid",22,"test","passphrase","/",KeyPath:path);
            CredentialStore.Save(root,profile);Check(CredentialStore.Load(root)==profile,"key profile DPAPI");
            CredentialStore.Forget(root);
        }finally{File.Delete(path);}
    }
    static void Cache()
    {
        using var cache=new DragCache(TransferBudget.DragCachePath);string folder=cache.CreateFolder();string p=Path.Combine(folder,"x");File.WriteAllBytes(p,new byte[16]);
        using(var reader=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){cache.Release(folder);cache.Sweep(TimeSpan.FromHours(24));Check(File.Exists(p),"active cache deleted");}
        cache.Sweep(TimeSpan.FromHours(24));Check(!Directory.Exists(folder),"released cache retained");
        string advertised=cache.CreateFolder();string ap=Path.Combine(advertised,"a");File.WriteAllText(ap,"x");
        cache.Release(advertised,true);cache.Release(advertised);cache.Sweep(TimeSpan.FromHours(24));
        Check(File.Exists(ap),"advertised lease shortened");
        cache.Release(advertised,confirmed:true);cache.Sweep(TimeSpan.FromHours(24));
        Check(!Directory.Exists(advertised),"confirmed cache not removed");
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
    static void Traffic()
    {
        var up=new TransferState(2,true);up.Workers[0].WireBytes=100;up.Workers[1].WireBytes=50;up.VerificationBytes=120;up.RetryAttempts=1;
        Check(TrafficSnapshot.From(up)==new TrafficSnapshot(150,0,120,1),"upload and verification separate");
        var down=new TransferState(1);down.Workers[0].WireBytes=42;
        Check(TrafficSnapshot.From(down)==new TrafficSnapshot(0,42,0,0),"download direction");
    }
    static void Adaptive()
    {
        var a=new AdaptivePolicy(12,true);Check(a.Limit==4,"start at four");a.Observe(1000,10,false);Check(a.Limit==6,"probe up");a.Observe(1000,10,false);Check(a.Limit==6,"settle before judging");a.Observe(1000,10,false);Check(a.Limit==4,"no gain, revert");a.Observe(1,10,false);Check(a.Limit==4,"low rate is not failure");
        var manual=new AdaptivePolicy(12,false);manual.Observe(0,5,true);Check(manual.Limit==12,"fixed mode");
        var fail=new AdaptivePolicy(12,true);fail.Observe(0,1,true);Check(fail.Limit==2,"failure backoff");
        fail.Observe(0,1,true);Check(fail.Limit==2,"same failure burst does not halve again");
        fail.Observe(0,31,true);Check(fail.Limit==1,"later failure can back off");
        var reset=new AdaptivePolicy(12,true);reset.Observe(2000,10,false);reset.Rebaseline();Check(reset.Limit==4,"reset rebaselines probe");reset.Observe(2000,10,false);Check(reset.Limit==6,"reset does not reduce ceiling");
        var r=new ChunkWork(1);Check(r.TryTake(out var original),"reset chunk");r.Requeue(original);Check(r.TryTake(out var replay)&&replay==original,"reset preserves attempt budget");r.Complete();Check(r.Done,"one complete after replay");
        var st=new TransferState(1){AllowControls=true,AllowSkip=true};
        st.SetPhase(TransferPhase.ServerVerification);Check(!st.CanSkip&&!st.TryRequestSkip(st.ControlId),"upload preflight cannot be skipped");
        st.SetPhase(TransferPhase.Downloading);Check(!st.TryRequestReset("old")&&st.TryRequestReset(st.ControlId)&&!st.TryRequestReset(st.ControlId)&&st.ResetGeneration==1,"job scoped reset and throttle");
        st.SetPhase(TransferPhase.ServerVerification);st.BeginOptionalVerification(false);Check(!st.CanSkip,"mandatory verification");
        st.BeginOptionalVerification(true);Check(st.CanSkip&&!st.TryRequestSkip("old")&&st.TryRequestSkip(st.ControlId)&&!st.TryRequestSkip(st.ControlId),"optional skip one time");
        st.EndOptionalVerification();Check(!st.CanSkip,"skip closed");st.MarkVerificationSkipped();st.SetPhase(TransferPhase.Completed);Check(st.Phase.Label=="Completed (SHA-256 skipped)","honest completion label");
        st.DisableControls();Check(!st.CanReset&&!st.CanSkip,"controls disabled at end");
        var q=new ChunkWork(2);Check(q.TryTake(out var first)&&first.Index==0&&first.Attempt==1,"first chunk");Check(q.TryTake(out var second)&&second.Index==1,"second chunk");q.Retry(first);q.Complete();Check(!q.Done&&q.TryTake(out var retried)&&retried.Index==0&&retried.Attempt==2,"requeue ownership");q.Complete();Check(q.Done&&!q.TryTake(out _),"exactly two completions");
    }
    static void VerificationStrategies()
    {
        var state=new TransferState(1);
        var ct=CancellationToken.None;
        bool enabled=true;
        var digest=new byte[32];
        Check(VerificationPolicy.AttemptServer(ref enabled,true,()=>digest,state,ct)==digest&&enabled,"successful server digest");
        Check(VerificationPolicy.AttemptServer(ref enabled,true,()=>throw new ServerDigestUnavailable("fixture"),state,ct)==null&&!enabled,"auto fallback");
        enabled=true;
        Reject<ServerDigestUnavailable>(()=>VerificationPolicy.AttemptServer(ref enabled,false,()=>throw new ServerDigestUnavailable("fixture"),state,ct));
        int attempts=0;
        Check(VerificationPolicy.AttemptServer(ref enabled,false,()=>++attempts==1?throw new ServerDigestUnavailable("fixture"):digest,state,ct,(_,retry)=>retry?VerificationDecision.RetryServer:VerificationDecision.Stop)==digest&&attempts==2,"retry without payload replay");
        attempts=0;
        Reject<ServerDigestUnavailable>(()=>VerificationPolicy.AttemptServer(ref enabled,false,()=>{attempts++;throw new ServerDigestUnavailable("fixture");},state,ct,(_,retry)=>retry?VerificationDecision.RetryServer:VerificationDecision.Stop));
        Check(attempts==2,"retry bounded");
        Reject<IOException>(()=>VerificationPolicy.AttemptServer(ref enabled,true,()=>throw new IOException("mismatch"),state,ct));
        Reject<HostKeyException>(()=>VerificationPolicy.AttemptServer(ref enabled,true,()=>throw new HostKeyException("unexpected","expected",new IOException()),state,ct));
        using var stop=new CancellationTokenSource();stop.Cancel();
        Reject<OperationCanceledException>(()=>VerificationPolicy.AttemptServer(ref enabled,true,()=>digest,state,stop.Token));
        Check(enabled,"failure cannot relax verification");
        state.SetVerificationPhase(TransferPhase.LocalVerification,100);
        Check(state.Verifying&&state.VerificationTotal==100&&state.VerificationDone==0,"local phase");
        state.VerificationDone=100;
        state.SetVerificationPhase(TransferPhase.ReadbackVerification,100);
        Check(state.Verifying&&state.VerificationDone==0,"readback phase resets progress");
        Check(ServerHash.Deadline(1,true)==TimeSpan.FromSeconds(30)&&ServerHash.Deadline(1,false)<ServerHash.Deadline(1L<<33,false),"size-aware deadline");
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
    static void DavDiagnostics()
    {
        var error=new HttpRequestException(HttpRequestError.ConnectionError,"secret-marker",
            new SocketException(10053));
        string description=DavRemote.Describe(error);
        Check(description.Contains("ConnectionError")&&!description.Contains("secret-marker"),"safe error details");
        var unlimited=new WebDavUploadPacer(0);
        unlimited.WaitAsync(65536,CancellationToken.None).AsTask().GetAwaiter().GetResult();
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        Reject<OperationCanceledException>(()=>unlimited.WaitAsync(1,cancelled.Token).AsTask().GetAwaiter().GetResult());
        var paced=new WebDavUploadPacer(1);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        Task.WhenAll(paced.WaitAsync(65536,CancellationToken.None).AsTask(),
            paced.WaitAsync(65536,CancellationToken.None).AsTask()).GetAwaiter().GetResult();
        Check(clock.Elapsed.TotalMilliseconds>=50,"shared pacing");
    }
    static void DavUpload()
    {
        string local=Path.Combine(root,"upload.pptx");byte[] expected=new byte[300123];new Random(9471).NextBytes(expected);File.WriteAllBytes(local,expected);
        var files=new System.Collections.Concurrent.ConcurrentDictionary<string,byte[]>();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var server=Task.Run(async ()=>{
            try{
                while(!stop.IsCancellationRequested){
                    using var client=await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream=client.GetStream();
                    var header=new MemoryStream();byte[] one=new byte[1];int matched=0;
                    while(matched<4){
                        if(header.Length>16384)throw new IOException("header limit");
                        await stream.ReadExactlyAsync(one.AsMemory(),stop.Token);header.WriteByte(one[0]);
                        matched=one[0]==(matched%2==0?13:10)?matched+1:one[0]==13?1:0;
                    }
                    var lines=Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                    var request=lines[0].Split(' ');string method=request[0],path=Uri.UnescapeDataString(request[1]);
                    int length=0;
                    foreach(var line in lines)if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);
                    if(length>1000000)throw new IOException("body limit");
                    byte[] body=new byte[length];await stream.ReadExactlyAsync(body.AsMemory(),stop.Token);
                    string response="";int status=200;
                    if(method=="PROPFIND"){response=Listing(files.Select(f=>Row(f.Key,f.Value.Length.ToString())).ToArray());status=207;}
                    else if(method=="PUT"){if(!files.TryAdd(path,body))status=412;else status=201;}
                    else if(method=="MOVE"){
                        var dest=lines.First(x=>x.StartsWith("Destination:",StringComparison.OrdinalIgnoreCase)).Split(':',2)[1].Trim();
                        if(!files.TryRemove(path,out var data)||!files.TryAdd(new Uri(dest).AbsolutePath,data))status=409;else status=201;
                    }else status=405;
                    byte[] payload=Encoding.UTF8.GetBytes(response);
                    byte[] reply=Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Result\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(reply,stop.Token);await stream.WriteAsync(payload,stop.Token);
                }
            }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        });
        try{
            using var dav=new DavRemote(new("http","127.0.0.1",port,"","","/"));
            var state=new TransferState(1,true);
            dav.Transfer(local,"/test.pptx",true,false,state,stop.Token);
            Check(files.TryGetValue("/test.pptx",out var actual)&&actual.AsSpan().SequenceEqual(expected),"PUT/MOVE content");
            Check(files.Count==1&&Interlocked.Read(ref state.Workers[0].WireBytes)==expected.Length,"temporary cleanup and accounting");
            dav.Transfer(local,"/again.pptx",true,false,state,stop.Token);
            Check(Interlocked.Read(ref state.Workers[0].WireBytes)==2L*expected.Length,"reused worker accounting");
            var states=new[]{new TransferState(1,true),new TransferState(1,true)};
            int entered=0;
            var bothStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            SmallFileScheduler.RunAsync(2,2,stop.Token,async (slot,item,ct)=>{
                if(Interlocked.Increment(ref entered)==2)bothStarted.TrySetResult();
                await bothStarted.Task.WaitAsync(ct);
                dav.Transfer(local,"/parallel-"+item+".pptx",true,false,states[slot],ct);
            }).GetAwaiter().GetResult();
            Check(files.Count==4&&Enumerable.Range(0,2).All(i=>files.TryGetValue("/parallel-"+i+".pptx",out var data)&&data.AsSpan().SequenceEqual(expected)),"parallel uploads");
        }finally{stop.Cancel();listener.Stop();try{server.GetAwaiter().GetResult();}catch(SocketException) when(stop.IsCancellationRequested){}}
    }
    static void QuickLookMediaTests()
    {
        var fixtures=new Dictionary<string,string>{
            ["aac"]="//FQQAOf/N4CAExhdmM2MS4xOS4xMDEAAjBADv/xUEABf/wBGCAH//FQQAF//AEYIAc=",
            ["flac"]="ZkxhQwAAACICQAJAAAANAAANAfQA8AAAAUDqfXvW7s6Z6zXaoeXx3s1ghAAALAwAAABMYXZmNjEuNy4xMDMBAAAAFAAAAGVuY29kZXI9TGF2ZjYxLjcuMTAz//h0CAABPz0AAAA92g==",
            ["m4a"]="AAAAHGZ0eXBNNEEgAAACAE00QSBpc29taXNvMgAAAAhmcmVlAAAAJW1kYXTeAgBMYXZjNjEuMTkuMTAxAAIwQA4BGCAHARggBwAAAwZtb292AAAAbG12aGQAAAAAAAAAAAAAAAAAAAPoAAAAKAABAAABAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAAACMXRyYWsAAABcdGtoZAAAAAMAAAAAAAAAAAAAAAEAAAAAAAAAKAAAAAAAAAAAAAAAAQEAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAACRlZHRzAAAAHGVsc3QAAAAAAAAAAQAAACgAAAQAAAEAAAAAAaltZGlhAAAAIG1kaGQAAAAAAAAAAAAAAAAAAKxEAAAK5FXEAAAAAAAtaGRscgAAAAAAAAAAc291bgAAAAAAAAAAAAAAAFNvdW5kSGFuZGxlcgAAAAFUbWluZgAAABBzbWhkAAAAAAAAAAAAAAAkZGluZgAAABxkcmVmAAAAAAAAAAEAAAAMdXJsIAAAAAEAAAEYc3RibAAAAGpzdHNkAAAAAAAAAAEAAABabXA0YQAAAAAAAAABAAAAAAAAAAAAAQAQAAAAAKxEAAAAAAA2ZXNkcwAAAAADgICAJQABAASAgIAXQBUAAAAAAH0AAAAOVQWAgIAFEghW5QAGgICAAQIAAAAgc3R0cwAAAAAAAAACAAAAAgAABAAAAAABAAAC5AAAABxzdHNjAAAAAAAAAAEAAAABAAAAAwAAAAEAAAAgc3RzegAAAAAAAAAAAAAAAwAAABUAAAAEAAAABAAAABRzdGNvAAAAAAAAAAEAAAAsAAAAGnNncGQBAAAAcm9sbAAAAAIAAAAB//8AAAAcc2JncAAAAAByb2xsAAAAAQAAAAMAAAABAAAAYXVkdGEAAABZbWV0YQAAAAAAAAAhaGRscgAAAAAAAAAAbWRpcmFwcGwAAAAAAAAAAAAAAAAsaWxzdAAAACSpdG9vAAAAHGRhdGEAAAABAAAAAExhdmY2MS43LjEwMw==",
            ["mov"]="AAAAFGZ0eXBxdCAgAAACAHF0ICAAAAAId2lkZQAAAs1tZGF0AAACrQYF//+p3EXpvebZSLeWLNgg2SPu73gyNjQgLSBjb3JlIDE2NCByMzEwOCAzMWUxOWY5IC0gSC4yNjQvTVBFRy00IEFWQyBjb2RlYyAtIENvcHlsZWZ0IDIwMDMtMjAyMyAtIGh0dHA6Ly93d3cudmlkZW9sYW4ub3JnL3gyNjQuaHRtbCAtIG9wdGlvbnM6IGNhYmFjPTEgcmVmPTMgZGVibG9jaz0xOjA6MCBhbmFseXNlPTB4MzoweDExMyBtZT1oZXggc3VibWU9NyBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0xIG1lX3JhbmdlPTE2IGNocm9tYV9tZT0xIHRyZWxsaXM9MSA4eDhkY3Q9MSBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3Bza2lwPTEgY2hyb21hX3FwX29mZnNldD0tMiB0aHJlYWRzPTEgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVjaW1hdGU9MSBpbnRlcmxhY2VkPTAgYmx1cmF5X2NvbXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0zIGJfcHlyYW1pZD0yIGJfYWRhcHQ9MSBiX2JpYXM9MCBkaXJlY3Q9MSB3ZWlnaHRiPTEgb3Blbl9nb3A9MCB3ZWlnaHRwPTIga2V5aW50PTI1MCBrZXlpbnRfbWluPTEgc2NlbmVjdXQ9NDAgaW50cmFfcmVmcmVzaD0wIHJjX2xvb2thaGVhZD00MCByYz1jcmYgbWJ0cmVlPTEgY3JmPTIzLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAAQZYiEABX//vfJ78Cm69vfgQAAAuttb292AAAAbG12aGQAAAAAAAAAAAAAAAAAAAPoAAAD6AABAAABAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAAACV3RyYWsAAABcdGtoZAAAAAMAAAAAAAAAAAAAAAEAAAAAAAAD6AAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAEAAAABAAAAAAACRlZHRzAAAAHGVsc3QAAAAAAAAAAQAAA+gAAAAAAAEAAAAAAc9tZGlhAAAAIG1kaGQAAAAAAAAAAAAAAAAAAEAAAABAAH//AAAAAAAtaGRscgAAAABtaGxydmlkZQAAAAAAAAAAAAAAAAxWaWRlb0hhbmRsZXIAAAF6bWluZgAAABR2bWhkAAAAAQAAAAAAAAAAAAAALGhkbHIAAAAAZGhscnVybCAAAAAAAAAAAAAAAAALRGF0YUhhbmRsZXIAAAAkZGluZgAAABxkcmVmAAAAAAAAAAEAAAAMdXJsIAAAAAEAAAEOc3RibAAAAKpzdHNkAAAAAAAAAAEAAACaYXZjMQAAAAAAAAABAAAAAEZGTVAAAAIAAAACAAAQABAASAAAAEgAAAAAAAAAARVMYXZjNjEuMTkuMTAxIGxpYngyNjQAAAAAAAAAAAAAABj//wAAADRhdmNDAWQACv/hABdnZAAKrNlewEQAAAMABAAAAwAIPEiWWAEABmjr48siwP34+AAAAAAQcGFzcAAAAAEAAAABAAAAGHN0dHMAAAAAAAAAAQAAAAEAAEAAAAAAHHN0c2MAAAAAAAAAAQAAAAEAAAABAAAAAQAAABRzdHN6AAAAAAAAAsUAAAABAAAAFHN0Y28AAAAAAAAAAQAAACQAAAAgdWR0YQAAABipc3dyAAxVxExhdmY2MS43LjEwMw==",
            ["mp3"]="SUQzBAAAAAAAIlRTU0UAAAAOAAADTGF2ZjYxLjcuMTAzAAAAAAAAAAAAAAD/+0DAAAAAAAAAAAAAAAAAAAAAAABJbmZvAAAADwAAAAUAAALAAGhoaGhoaGhoaGhoaGhoaGhoaGiOjo6Ojo6Ojo6Ojo6Ojo6Ojo6OjrS0tLS0tLS0tLS0tLS0tLS0tLS02tra2tra2tra2tra2tra2tra2tr//////////////////////////wAAAABMYXZjNjEuMTkAAAAAAAAAAAAAAAAkAwYAAAAAAAACwMvx0WoAAAAAAP/7EMQAA8AAAaQAAAAgAAA0gAAABExBTUUzLjEwMFVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVV//sSxCmDwAABpAAAACAAADSAAAAEVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVV//sQxFODwAABpAAAACAAADSAAAAEVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVX/+xLEfQPAAAGkAAAAIAAANIAAAARVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVX/+xDEpwPAAAGkAAAAIAAANIAAAARVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVQ==",
            ["mp4"]="AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAAIZnJlZQAAAs1tZGF0AAACrQYF//+p3EXpvebZSLeWLNgg2SPu73gyNjQgLSBjb3JlIDE2NCByMzEwOCAzMWUxOWY5IC0gSC4yNjQvTVBFRy00IEFWQyBjb2RlYyAtIENvcHlsZWZ0IDIwMDMtMjAyMyAtIGh0dHA6Ly93d3cudmlkZW9sYW4ub3JnL3gyNjQuaHRtbCAtIG9wdGlvbnM6IGNhYmFjPTEgcmVmPTMgZGVibG9jaz0xOjA6MCBhbmFseXNlPTB4MzoweDExMyBtZT1oZXggc3VibWU9NyBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0xIG1lX3JhbmdlPTE2IGNocm9tYV9tZT0xIHRyZWxsaXM9MSA4eDhkY3Q9MSBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3Bza2lwPTEgY2hyb21hX3FwX29mZnNldD0tMiB0aHJlYWRzPTEgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVjaW1hdGU9MSBpbnRlcmxhY2VkPTAgYmx1cmF5X2NvbXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0zIGJfcHlyYW1pZD0yIGJfYWRhcHQ9MSBiX2JpYXM9MCBkaXJlY3Q9MSB3ZWlnaHRiPTEgb3Blbl9nb3A9MCB3ZWlnaHRwPTIga2V5aW50PTI1MCBrZXlpbnRfbWluPTEgc2NlbmVjdXQ9NDAgaW50cmFfcmVmcmVzaD0wIHJjX2xvb2thaGVhZD00MCByYz1jcmYgbWJ0cmVlPTEgY3JmPTIzLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAAQZYiEABX//vfJ78Cm69vfgQAAAxRtb292AAAAbG12aGQAAAAAAAAAAAAAAAAAAAPoAAAD6AABAAABAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAAACP3RyYWsAAABcdGtoZAAAAAMAAAAAAAAAAAAAAAEAAAAAAAAD6AAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAEAAAAAAEAAAABAAAAAAACRlZHRzAAAAHGVsc3QAAAAAAAAAAQAAA+gAAAAAAAEAAAAAAbdtZGlhAAAAIG1kaGQAAAAAAAAAAAAAAAAAAEAAAABAAFXEAAAAAAAtaGRscgAAAAAAAAAAdmlkZQAAAAAAAAAAAAAAAFZpZGVvSGFuZGxlcgAAAAFibWluZgAAABR2bWhkAAAAAQAAAAAAAAAAAAAAJGRpbmYAAAAcZHJlZgAAAAAAAAABAAAADHVybCAAAAABAAABInN0YmwAAAC+c3RzZAAAAAAAAAABAAAArmF2YzEAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAEAAQAEgAAABIAAAAAAAAAAEVTGF2YzYxLjE5LjEwMSBsaWJ4MjY0AAAAAAAAAAAAAAAY//8AAAA0YXZjQwFkAAr/4QAXZ2QACqzZXsBEAAADAAQAAAMACDxIllgBAAZo6+PLIsD9+PgAAAAAEHBhc3AAAAABAAAAAQAAABRidHJ0AAAAAAAAFigAAAAAAAAAGHN0dHMAAAAAAAAAAQAAAAEAAEAAAAAAHHN0c2MAAAAAAAAAAQAAAAEAAAABAAAAAQAAABRzdHN6AAAAAAAAAsUAAAABAAAAFHN0Y28AAAAAAAAAAQAAADAAAABhdWR0YQAAAFltZXRhAAAAAAAAACFoZGxyAAAAAAAAAABtZGlyYXBwbAAAAAAAAAAAAAAAACxpbHN0AAAAJKl0b28AAAAcZGF0YQAAAAEAAAAATGF2ZjYxLjcuMTAz",
            ["ogg"]="T2dnUwACAAAAAAAAAAC2R3jBAAAAAOfn9G4BHgF2b3JiaXMAAAAAAUAfAAAAAAAAgFcAAAAAAACZAU9nZ1MAAAAAAAAAAAAAtkd4wQEAAADIgVeXCz////////////+1A3ZvcmJpcwwAAABMYXZmNjEuNy4xMDMBAAAAHwAAAGVuY29kZXI9TGF2YzYxLjE5LjEwMSBsaWJ2b3JiaXMBBXZvcmJpcxJCQ1YBAAABAAxSFCElGVNKYwiVUlIpBR1jUFtHHWPUOUYhZBBTiEkZpXtPKpVYSsgRUlgpRR1TTFNJlVKWKUUdYxRTSCFT1jFloXMUS4ZJCSVsTa50FkvomWOWMUYdY85aSp1j1jFFHWNSUkmhcxg6ZiVkFDpGxehifDA6laJCKL7H3lLpLYWKW4q91xpT6y2EGEtpwQhhc+211dxKasUYY4wxxsXiUyiC0JBVAAABAABABAFCQ1YBAAoAAMJQDEVRgNCQVQBABgCAABRFcRTHcRxHkiTLAkJDVgEAQAAAAgAAKI7hKJIjSZJkWZZlWZameZaouaov+64u667t6roOhIasBADIAAAYhiGH3knMkFOQSSYpVcw5CKH1DjnlFGTSUsaYYoxRzpBTDDEFMYbQKYUQ1E45pQwiCENInWTOIEs96OBi5zgQGrIiAIgCAACMQYwhxpBzDEoGIXKOScggRM45KZ2UTEoorbSWSQktldYi55yUTkompbQWUsuklNZCKwUAAAQ4AAAEWAiFhqwIAKIAABCDkFJIKcSUYk4xh5RSjinHkFLMOcWYcowx6CBUzDHIHIRIKcUYc0455iBkDCrmHIQMMgEAAAEOAAABFkKhISsCgDgBAIMkaZqlaaJoaZooeqaoqqIoqqrleabpmaaqeqKpqqaquq6pqq5seZ5peqaoqp4pqqqpqq5rqqrriqpqy6ar2rbpqrbsyrJuu7Ks256qyrapurJuqq5tu7Js664s27rkearqmabreqbpuqrr2rLqurLtmabriqor26bryrLryratyrKua6bpuqKr2q6purLtyq5tu7Ks+6br6rbqyrquyrLu27au+7KtC7vourauyq6uq7Ks67It67Zs20LJ81TVM03X9UzTdVXXtW3VdW1bM03XNV1XlkXVdWXVlXVddWVb90zTdU1XlWXTVWVZlWXddmVXl0XXtW1Vln1ddWVfl23d92VZ133TdXVblWXbV2VZ92Vd94VZt33dU1VbN11X103X1X1b131htm3fF11X11XZ1oVVlnXf1n1lmHWdMLqurqu27OuqLOu+ruvGMOu6MKy6bfyurQvDq+vGseu+rty+j2rbvvDqtjG8um4cu7Abv+37xrGpqm2brqvrpivrumzrvm/runGMrqvrqiz7uurKvm/ruvDrvi8Mo+vquirLurDasq/Lui4Mu64bw2rbwu7aunDMsi4Mt+8rx68LQ9W2heHVdaOr28ZvC8PSN3a+AACAAQcAgAATykChISsCgDgBAAYhCBVjECrGIIQQUgohpFQxBiFjDkrGHJQQSkkhlNIqxiBkjknIHJMQSmiplNBKKKWlUEpLoZTWUmotptRaDKG0FEpprZTSWmopttRSbBVjEDLnpGSOSSiltFZKaSlzTErGoKQOQiqlpNJKSa1lzknJoKPSOUippNJSSam1UEproZTWSkqxpdJKba3FGkppLaTSWkmptdRSba21WiPGIGSMQcmck1JKSamU0lrmnJQOOiqZg5JKKamVklKsmJPSQSglg4xKSaW1kkoroZTWSkqxhVJaa63VmFJLNZSSWkmpxVBKa621GlMrNYVQUgultBZKaa21VmtqLbZQQmuhpBZLKjG1FmNtrcUYSmmtpBJbKanFFluNrbVYU0s1lpJibK3V2EotOdZaa0ot1tJSjK21mFtMucVYaw0ltBZKaa2U0lpKrcXWWq2hlNZKKrGVklpsrdXYWow1lNJiKSm1kEpsrbVYW2w1ppZibLHVWFKLMcZYc0u11ZRai621WEsrNcYYa2415VIAAMCAAwBAgAlloNCQlQBAFAAAYAxjjEFoFHLMOSmNUs45JyVzDkIIKWXOQQghpc45CKW01DkHoZSUQikppRRbKCWl1losAACgwAEAIMAGTYnFAQoNWQkARAEAIMYoxRiExiClGIPQGKMUYxAqpRhzDkKlFGPOQcgYc85BKRljzkEnJYQQQimlhBBCKKWUAgAAChwAAAJs0JRYHKDQkBUBQBQAAGAMYgwxhiB0UjopEYRMSielkRJaCylllkqKJcbMWomtxNhICa2F1jJrJcbSYkatxFhiKgAA7MABAOzAQig0ZCUAkAcAQBijFGPOOWcQYsw5CCE0CDHmHIQQKsaccw5CCBVjzjkHIYTOOecghBBC55xzEEIIoYMQQgillNJBCCGEUkrpIIQQQimldBBCCKGUUgoAACpwAAAIsFFkc4KRoEJDVgIAeQAAgDFKOSclpUYpxiCkFFujFGMQUmqtYgxCSq3FWDEGIaXWYuwgpNRajLV2EFJqLcZaQ0qtxVhrziGl1mKsNdfUWoy15tx7ai3GWnPOuQAA3AUHALADG0U2JxgJKjRkJQCQBwBAIKQUY4w5h5RijDHnnENKMcaYc84pxhhzzjnnFGOMOeecc4wx55xzzjnGmHPOOeecc84556CDkDnnnHPQQeicc845CCF0zjnnHIQQCgAAKnAAAAiwUWRzgpGgQkNWAgDhAACAMZRSSimllFJKqKOUUkoppZRSAiGllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimllFJKKaWUUkoppZRSSimVUkoppZRSSimllFJKKaUAIN8KBwD/BxtnWEk6KxwNLjRkJQAQDgAAGMMYhIw5JyWlhjEIpXROSkklNYxBKKVzElJKKYPQWmqlpNJSShmElGILIZWUWgqltFZrKam1lFIoKcUaS0qppdYy5ySkklpLrbaYOQelpNZaaq3FEEJKsbXWUmuxdVJSSa211lptLaSUWmstxtZibCWlllprqcXWWkyptRZbSy3G1mJLrcXYYosxxhoLAOBucACASLBxhpWks8LR4EJDVgIAIQEABDJKOeecgxBCCCFSijHnoIMQQgghREox5pyDEEIIIYSMMecghBBCCKGUkDHmHIQQQgghhFI65yCEUEoJpZRSSucchBBCCKWUUkoJIYQQQiillFJKKSGEEEoppZRSSiklhBBCKKWUUkoppYQQQiillFJKKaWUEEIopZRSSimllBJCCKGUUkoppZRSQgillFJKKaWUUkooIYRSSimllFJKCSWUUkoppZRSSikhlFJKKaWUUkoppQAAgAMHAIAAI+gko8oibDThwgMQAAAAAgACTACBAYKCUQgChBEIAAAAAAAIAPgAAEgKgIiIaOYMDhASFBYYGhweICIkAAAAAAAAAAAAAAAABE9nZ1MABEABAAAAAAAAtkd4wQIAAABwBThfAwEBAQAAAA==",
            ["opus"]="T2dnUwACAAAAAAAAAAAP+grHAAAAAGDfdfsBE09wdXNIZWFkAQE4AYC7AAAAAABPZ2dTAAAAAAAAAAAAAA/6CscBAAAAQaryTwE9T3B1c1RhZ3MMAAAATGF2ZjYxLjcuMTAzAQAAAB0AAABlbmNvZGVyPUxhdmM2MS4xOS4xMDEgbGlib3B1c09nZ1MABPgTAAAAAAAAD/oKxwIAAACiUvAoBgMDAwMDA/j//vj//vj//vj//vj//vj//g==",
            ["wav"]="UklGRsYCAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAATElTVBoAAABJTkZPSVNGVA0AAABMYXZmNjEuNy4xMDMAAGRhdGGAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==",
            ["webm"]="GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZwEAAAAAAAHmEU2bdLpNu4tTq4QVSalmU6yBoU27i1OrhBZUrmtTrIHWTbuMU6uEElTDZ1OsggEjTbuMU6uEHFO7a1OsggHQ7AEAAAAAAABZAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVSalmsCrXsYMPQkBNgIxMYXZmNjEuNy4xMDNXQYxMYXZmNjEuNy4xMDNEiYhAj0AAAAAAABZUrmvIrgEAAAAAAAA/14EBc8WItm1iJBhPOZ6cgQAitZyDdW5kiIEAhoVWX1ZQOIOBASPjg4Q7msoA4JCwgRC6gRCagQJVsIRVuYEBElTDZ/tzc59jwIBnyJlFo4dFTkNPREVSRIeMTGF2ZjYxLjcuMTAzc3PWY8CLY8WItm1iJBhPOZ5nyKFFo4dFTkNPREVSRIeUTGF2YzYxLjE5LjEwMSBsaWJ2cHhnyKFFo4hEVVJBVElPTkSHkzAwOjAwOjAxLjAwMDAwMDAwMAAfQ7Z1qOeBAKOjgQAAgBACAJ0BKhAAEAAARwiFhYiZhIgCAgAMDWAA/v+rUIAcU7trkbuPs4EAt4r3gQHxggGj8IED",
        };
        foreach(var (kind,encoded) in fixtures){
            byte[] bytes=Convert.FromBase64String(encoded);
            Check(QuickLook.Kind("sample."+kind)==kind,"media extension "+kind);
            var content=QuickLook.Decode(kind,bytes);
            Check(content.Kind==QuickLookMedia.DisplayKind(kind)&&content.Media==bytes&&content.Image==null&&content.Mime.StartsWith(content.Kind+"/",StringComparison.Ordinal),"media fixture "+kind);
            Reject<QuickLook.Rejected>(()=>QuickLook.Decode(kind,Encoding.UTF8.GetBytes("<html>fake media</html>")));
            Reject<QuickLook.Rejected>(()=>QuickLook.Decode(kind,bytes[..3]));
        }
        Check(QuickLook.Kind("sample.m3u8")==""&&QuickLook.Kind("sample.mpd")==""&&QuickLook.Kind("sample.exe")=="","no external playlists");
        Check(QuickLook.Limit("mp3")==QuickLookMedia.AudioLimit&&QuickLook.Limit("mp4")==QuickLookMedia.VideoLimit,"media caps");
        Reject<QuickLook.Rejected>(()=>QuickLook.CheckLength(QuickLookMedia.VideoLimit+1L,QuickLookMedia.VideoLimit));
        byte[] b=Enumerable.Range(0,10).Select(x=>(byte)x).ToArray();
        void Response(string method,string? range,int status,byte[] expected,string? contentRange,bool media=true){
            var result=PreviewHttp.Create(b,"video/mp4",method,range,media);
            using var body=result.Body;using var output=new MemoryStream();
            body.CopyTo(output);Check(result.Status==status&&output.ToArray().AsSpan().SequenceEqual(expected),"range response "+range);
            Check(result.Headers.Contains("Cache-Control: no-store")&&result.Headers.Contains("X-Content-Type-Options: nosniff"),"response hardening");
            Check(contentRange==null?!result.Headers.Contains("Content-Range:"):result.Headers.Contains("Content-Range: "+contentRange+"\r\n"),"content range "+range);
        }
        Response("GET",null,200,b,null);
        Response("HEAD","bytes=3-5",200,[],null);
        Response("GET","bytes=3-5",206,[3,4,5],"bytes 3-5/10");
        Response("GET","bytes=8-",206,[8,9],"bytes 8-9/10");
        Response("GET","bytes=-2",206,[8,9],"bytes 8-9/10");
        Response("GET","bytes=-999",206,b,"bytes 0-9/10");
        Response("GET","bytes=7-200",206,[7,8,9],"bytes 7-9/10");
        foreach(string range in new[]{"bytes=10-","bytes=5-4","bytes=-0","bytes=0-1,3-4","bytes=+1-","bytes=999999999999999999999-","items=1-2","bytes=1 -2","bytes=--2","bytes=","bytes=-","bytes=0-1\r\nInjected: true"})
            Response("GET",range,416,[],"bytes */10");
        Response("GET","bytes=3-5",200,b,null,false);
        using(var range=PreviewHttp.Create(b,"video/mp4","GET","bytes=3-5",true).Body){
            Check(range.Length==3&&range.Position==0&&!range.CanWrite,"read-only slice");
            Check(range.ReadByte()==3&&range.Seek(2,SeekOrigin.Begin)==2&&range.ReadByte()==5&&range.ReadByte()==-1,"slice seek");
        }
        Check(QuickLook.Read(new MemoryStream(b),b.Length,16,CancellationToken.None).AsSpan().SequenceEqual(b),"known length fast path");
        Reject<IOException>(()=>QuickLook.Read(new MemoryStream(b),9,16,CancellationToken.None));
        Reject<IOException>(()=>QuickLook.Read(new MemoryStream(b),11,16,CancellationToken.None));
        Reject<QuickLook.Rejected>(()=>QuickLook.Read(new MemoryStream(b),10,9,CancellationToken.None));
        string file=Path.Combine(root,"media-preview.mp3");
        File.WriteAllBytes(file,Convert.FromBase64String(fixtures["mp3"]));
        Check(QuickLook.Decode("mp3",QuickLook.Local(file,QuickLookMedia.AudioLimit,CancellationToken.None)).Kind=="audio","local pinned audio");
        using(var server=new Fixture(method=>method=="PROPFIND"?Listing(Row("/clip.mp3","3")):"longer than listed"))
        using(var dav=server.Open())Reject<IOException>(()=>dav.Preview("/clip.mp3",3,QuickLookMedia.AudioLimit,CancellationToken.None));
    }

    static void QuickLookTests()
    {
        var ct=CancellationToken.None;
        Check(QuickLook.Kind("x.SVG")=="text"&&QuickLook.Kind("x.html")=="text"&&QuickLook.Kind("x.exe")==""&&QuickLook.Kind("x.JPEG")=="jpeg","format allowlist");
        string literal="<script>alert(1)</script>\n文字";
        var text=QuickLook.Decode("text",Encoding.UTF8.GetBytes(literal));
        Check(text.Text==literal&&text.Image==null,"source text unchanged");
        Check(QuickLook.Decode("text",[0xff,0xfe,0x41,0]).Text=="A","UTF16 BOM");
        Check(QuickLook.Decode("text",Encoding.UTF8.GetBytes("x\u202ey")).Text=="x[U+202E]y","visible bidi");
        Reject<QuickLook.Rejected>(()=>QuickLook.Decode("text",[0xff,0xff]));
        Reject<QuickLook.Rejected>(()=>QuickLook.Decode("text",[0,1]));
        Reject<QuickLook.Rejected>(()=>QuickLook.Decode("png",Encoding.UTF8.GetBytes(literal)));
        Reject<QuickLook.Rejected>(()=>QuickLook.Read(new MemoryStream(new byte[9]),-1,8,ct));
        Reject<IOException>(()=>QuickLook.Read(new MemoryStream(new byte[4]),5,8,ct));
        using(var bounded=new QuickLook.BoundedOutput(8)){
            bounded.Write(new byte[8]);Reject<QuickLook.Rejected>(()=>bounded.WriteByte(1));
            Reject<QuickLook.Rejected>(()=>bounded.SetLength(9));Reject<QuickLook.Rejected>(()=>bounded.Position=9);
            Check(bounded.Length==8,"bounded output unchanged");
        }
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();Reject<OperationCanceledException>(()=>QuickLook.Read(new MemoryStream([1,2]),2,8,cancel.Token));}
        var samples=new Dictionary<string,string>{
            ["png"]="iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAFElEQVR4nGNcpRHFwMDAxMDAgKAAFugBMg0J8+sAAAAASUVORK5CYII=",
            ["jpeg"]="/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAADAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDlKKKKs+2P/9k=",
            ["gif"]="R0lGODdhAgADAIEAAKooWgAAAAAAAAAAACwAAAAAAgADAAAIBgABCBwYEAA7",
            ["webp"]="UklGRjQAAABXRUJQVlA4ICgAAABwAQCdASoCAAMAAUAmJaACdAFAAAD+8NWNdv/XAf/84D//nAfw1AAA",
        };
        foreach(var (kind,encoded) in samples){
            byte[] bytes=Convert.FromBase64String(encoded);
            var content=QuickLook.Decode(kind,bytes);Check(content.Width==2&&content.Height==3&&content.Image==bytes,"static "+kind);
            Reject<QuickLook.Rejected>(()=>QuickLook.Decode(kind,bytes[..(bytes.Length/2)]));
        }
        byte[] jpeg=Convert.FromBase64String(samples["jpeg"]);
        foreach(byte marker in new byte[]{0x01,0x02,0xbf,0xc8,0xcc,0xdc,0xde,0xdf}){
            // Small malformed marker in an otherwise tiny fixture; no decoder invocation.
            byte[] malformed=[..jpeg[..2],0xff,marker,0,2,..jpeg[2..]];
            Reject<QuickLook.Rejected>(()=>QuickLook.Decode("jpeg",malformed));
        }
        byte[] png=Convert.FromBase64String(samples["png"]);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16),99999);
        Reject<QuickLook.Rejected>(()=>QuickLook.Decode("png",png));
        Reject<QuickLook.Rejected>(()=>QuickLook.Decode("gif",Convert.FromBase64String("R0lGODlhAgADAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAAAgADAAAIBgABCBwYEAAh+QQBCgABACwAAAAAAgADAIEAAP8AAAAAAAAAAAAIBgABCBwYEAA7")));
        string path=Path.Combine(root,"quick-look.txt");File.WriteAllText(path,literal,new UTF8Encoding(false));
        Check(QuickLook.Decode("text",QuickLook.Local(path,QuickLook.TextLimit,ct)).Text==literal,"pinned local source");
        Check(File.ReadAllText(path)==literal,"preview does not modify source");
        using(var fixture=new Fixture(method=>method=="PROPFIND"?Listing(Row("/ok.txt")):"fixture"))
        using(var dav=fixture.Open())Check(Encoding.UTF8.GetString(dav.Preview("/ok.txt",7,8,ct))=="fixture","DAV memory preview");
        using(var fixture=new Fixture(method=>method=="PROPFIND"?Listing(Row("/ok.txt")):"longer than expected"))
        using(var dav=fixture.Open())Reject<IOException>(()=>dav.Preview("/ok.txt",7,8,ct));
    }

    static void CliTests()
    {
        string pin="SHA256:"+Convert.ToBase64String(new byte[32]).TrimEnd('=');
        string[] get=["get","--host","example.test","--user","me","--host-key",pin,"--remote","/file","--output","file.bin"];
        string[] http=["http","--url","https://example.test/a","--output","file.bin"];
        var valid=CliProgram.Parse([..get,"--workers","64","--chunk","256","--resume","--verify","--secondary-host","::1","--secondary-host-key",pin],_=>null);
        Check(valid.Workers==64&&valid.Chunk==256L*1048576&&valid.Resume&&valid.Verify&&valid.SecondaryHost=="::1","multi-stream CLI");
        Check(CliProgram.Parse(http,_=>null).Workers==8,"default workers");
        Check(CliProgram.Parse([..get,"--verify","--auto-hash"],_=>null).AutoHash,"explicit CLI auto");
        Check(CliProgram.Parse([..get,"--secondary-host","example.test","--secondary-host-key",pin],_=>null).SecondaryHost=="example.test","dual accepted; engine forces verification");
        Check(CliProgram.Parse(["http","--url-env","--output","file.bin"],name=>name=="MS_SFTP_URL"?"https://example.test/a?token=hidden":null).Url.Contains("token=hidden"),"environment URL");
        foreach(string[] invalid in new string[][] {
            [..http,"--password","secret"],[..http,"--workers","65"],[..http,"--workers","0"],[..http,"--workers","8","--workers","9"],
            [..http,"--chunk","257"],[..http,"--sha256","bad"],[..http,"--url-env"],[..http,"--proxy-kind","http"],[..http,"--fixed"],
            [..get,"--secondary-host","example.test"],[..get,"--server-hash"],[..get,"--auto-hash"],[..get,"--verify","--server-hash","--auto-hash"],
            ["get","--host","example.test","--user","me","--remote","/file","--output","file.bin"],
            ["get","--host","example.test","--user","me","--host-key","SHA256:bad","--remote","/file","--output","file.bin"],
            ["get","--host","example.test","--user","me","--host-key",pin,"--remote","/../file","--output","file.bin"],
            ["put","--host","example.test","--user","me","--host-key",pin,"--remote","/file","--input","file.bin","--resume"]
        })Reject<CliProgram.Usage>(()=>CliProgram.Parse(invalid,_=>null));
        foreach(string cmd in new[]{"","http","get","put","ls","network"}){
            using var a=new StringWriter();using var b=new StringWriter();using var err=new StringWriter();
            string[] prefix=cmd==""?[]:[cmd];
            Check(CliProgram.Run([..prefix,"-h"],a,err,CancellationToken.None,root).GetAwaiter().GetResult()==0,"short help");
            Check(CliProgram.Run([..prefix,"--help"],b,err,CancellationToken.None,root).GetAwaiter().GetResult()==0,"long help");
            Check(a.ToString()==b.ToString()&&a.ToString().Contains("Usage:")&&err.ToString().Length==0,"matching aliases");
        }
        Check(!CliProgram.Help("put").Contains("--resume"),"upload help has no resume");
        Reject<CliProgram.Usage>(()=>CliProgram.LocalFile(Path.Combine(root,"drag-cache","file.bin"),root));
        Reject<CliProgram.Usage>(()=>CliProgram.LocalFile(Path.Combine(root,"file.bin:stream"),root));
        using var server=new DirectFixture();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        string path=Path.Combine(root,"cli-download.bin"),bad=Path.Combine(root,"cli-rejected.bin");
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(server.Payload));
        string[] download=["http","--url",$"http://127.0.0.1:{server.Port}/range","--output",path,"--sha256",hash,"--quiet"];
        int Run(string[] args,int expected){
            using var output=new StringWriter();using var errors=new StringWriter();
            var rc=CliProgram.Run(args,output,errors,cts.Token,root).GetAwaiter().GetResult();
            using var result=System.Text.Json.JsonDocument.Parse(output.ToString());
            Check(rc==expected&&result.RootElement.GetProperty("ok").GetBoolean()==(expected==0),"CLI exit/JSON: "+errors);
            Check(!output.ToString().Contains("127.0.0.1")&&!errors.ToString().Contains("127.0.0.1"),"no URL disclosure");
            return rc;
        }
        Run(download,0);Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(server.Payload),"CLI payload");
        SecurityHardening.RequireInternetZone(path);
        Run(download,2);
        Run(["http","--url",$"http://127.0.0.1:{server.Port}/html","--output",bad,"--quiet"],4);
        Check(!File.Exists(bad),"CLI HTML rejection");
        Run(["http","--url",$"http://127.0.0.1:{server.Port}/range","--output",bad,"--sha256",new string('0',64),"--quiet"],4);
        Check(!File.Exists(bad),"CLI digest rejection");
    }

    static void HttpDirectTests()
    {
        using var server=new DirectFixture();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        string Url(string path)=>"http://127.0.0.1:"+server.Port+path;
        foreach(string invalid in new[]{"file:///C:/test","http://user:pass@localhost/a","http://localhost/a#b"})
            Reject<HttpDirectDownload.Rejected>(()=>HttpDirectDownload.ParseUrl(invalid));
        Check(HttpDirectDownload.LooksLikePage(Encoding.UTF8.GetBytes("  <!-- comment --> <!DOCTYPE html>")),"HTML sniff");
        Check(!HttpDirectDownload.LooksLikePage(Encoding.UTF8.GetBytes("plain text")),"text is allowed");
        foreach(string path in new[]{"/html","/sniff","/bad-range"})
            Reject<HttpDirectDownload.Rejected>(()=>{using var job=HttpDirectDownload.Open(Url(path),null,ct);});
        string plain=Path.Combine(root,"http-plain.bin");
        using(var job=HttpDirectDownload.Open(Url("/plain"),null,ct)){
            Check(!job.Ranged&&job.Name=="fixture.bin","single stream name");
            job.Run(plain,512,false,true,null,new TransferState(1),ct);
        }
        Check(File.ReadAllBytes(plain).AsSpan().SequenceEqual(server.Payload),"single stream payload");
        SecurityHardening.RequireInternetZone(plain);
        string unknown=Path.Combine(root,"http-unknown.bin");
        using(var job=HttpDirectDownload.Open(Url("/unknown"),null,ct)){
            Check(job.Size==-1&&!job.Ranged,"unknown length");
            job.Run(unknown,512,false,false,null,new TransferState(1),ct);
        }
        Check(File.ReadAllBytes(unknown).AsSpan().SequenceEqual(server.Payload),"unknown length payload");
        string empty=Path.Combine(root,"http-empty.bin");
        using(var job=HttpDirectDownload.Open(Url("/empty"),null,ct)){
            Check(job.Size==0,"empty file fallback");
            job.Run(empty,512,false,false,null,new TransferState(1),ct);
        }
        Check(new FileInfo(empty).Length==0,"empty file downloaded");
        using(var job=HttpDirectDownload.Open(Url("/unsafe-name"),null,ct))Check(job.Name=="download.bin","unsafe disposition name ignored");
        string ranged=Path.Combine(root,"http-ranges.bin");
        using(var job=HttpDirectDownload.Open(Url("/range"),null,ct)){
            Check(job.Ranged&&job.Size==server.Payload.Length,"strong range");
            using(var partial=new DownloadResume(ranged,job.ResumeIdentity(ranged,512),job.Size,512)){
                RandomAccess.Write(partial.Data.SafeFileHandle,server.Payload.AsSpan(0,512),0);partial.Record(0);
            }
            var state=new TransferState(4);
            job.Run(ranged,512,true,false,null,state,ct);
            Check(state.VerificationBytes==server.Payload.Length,"resumed content verified");
        }
        Check(File.ReadAllBytes(ranged).AsSpan().SequenceEqual(server.Payload),"range payload");
        SecurityHardening.RequireInternetZone(ranged);
        string bad=Path.Combine(root,"http-changed.bin");
        using(var job=HttpDirectDownload.Open(Url("/changed"),null,ct))
            Reject<HttpDirectDownload.Rejected>(()=>job.Run(bad,512,false,false,null,new TransferState(2),ct));
        Check(!File.Exists(bad),"changed ETag never committed");
        string wrong=Path.Combine(root,"http-hash.bin");
        using(var job=HttpDirectDownload.Open(Url("/plain"),null,ct))
            Reject<HttpDirectDownload.Rejected>(()=>job.Run(wrong,512,false,false,new byte[32],new TransferState(1),ct));
        Check(!File.Exists(wrong)&&TransferBudget.ReservedBytes==0,"hash mismatch never committed");
        using(var job=HttpDirectDownload.Open(Url("/weak"),null,ct))Check(!job.Ranged,"weak ETag falls back to full GET");
        using(var job=HttpDirectDownload.Open(Url("/redirect"),null,ct))Check(job.Ranged,"redirect resolved");
        Reject<System.Net.Http.HttpRequestException>(()=>{using var job=HttpDirectDownload.Open(Url("/cross-origin"),null,ct);});
    }
    sealed class DirectFixture:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();readonly Task worker;
        public int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
        public byte[] Payload {get;}=Enumerable.Range(0,2048).Select(i=>(byte)(i%251)).ToArray();
        public DirectFixture(){
            listener.Start();
            worker=Task.Run(async()=>{
                while(!stop.IsCancellationRequested){
                    using var socket=await listener.AcceptTcpClientAsync(stop.Token);
                    try{
                        using var stream=socket.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);
                        var line=await reader.ReadLineAsync(stop.Token);if(line==null)continue;
                        string path=line.Split(' ')[1],range="";
                        while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(stop.Token)))if(line.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))range=line[6..].Trim();
                        string status="200 OK",extra="Content-Disposition: attachment; filename=fixture.bin\r\n",mime="application/octet-stream";
                        byte[] body=Payload;
                        if(path=="/html"||path=="/sniff"){body=Encoding.UTF8.GetBytes("<!DOCTYPE html><html>login</html>");if(path=="/html")mime="text/html";}
                        else if(path=="/cross-origin"){status="302 Found";extra="Location: http://127.0.0.1:"+(Port==1?2:1)+"/range\r\n";body=[];}
                        else if(path=="/redirect"){status="302 Found";extra="Location: /range\r\n";body=[];}
                        else if(path=="/empty"){if(range.Length>0)status="416 Range Not Satisfiable";body=[];}
                        else if(path=="/unsafe-name"){extra="Content-Disposition: attachment; filename=CON.txt\r\n";}
                        else if(path is "/range" or "/weak" or "/bad-range" or "/changed"){
                            string etag=path=="/weak"?"W/\"fixture\"":"\"fixture\"";
                            if(range.StartsWith("bytes=")){
                                var parts=range[6..].Split('-');int first=int.Parse(parts[0]),last=Math.Min(Payload.Length-1,int.Parse(parts[1]));
                                status="206 Partial Content";body=Payload[first..(last+1)];
                                extra+=$"Content-Range: bytes {(path=="/bad-range"?first+1:first)}-{last}/{Payload.Length}\r\n";
                                if(path=="/changed"&&last!=Payload.Length-1)etag="\"changed\"";
                            }
                            extra+="ETag: "+etag+"\r\n";
                        }
                        string framing=path=="/unknown"?"":$"Content-Length: {body.Length}\r\n";
                        byte[] headers=Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {mime}\r\n{framing}{extra}Connection: close\r\n\r\n");
                        await stream.WriteAsync(headers,stop.Token);await stream.WriteAsync(body,stop.Token);
                    }catch(IOException){}catch(SocketException){}
                }
            });
        }
        public void Dispose(){stop.Cancel();listener.Stop();try{worker.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(stop.IsCancellationRequested){}stop.Dispose();}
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
        public int Port=>((IPEndPoint)listener.LocalEndpoint).Port; public string? LastRequest;
        public Fixture(Func<string,string> body){listener.Start();worker=Task.Run(async()=>{while(!stop.IsCancellationRequested){using var client=await listener.AcceptTcpClientAsync(stop.Token);using var stream=client.GetStream();using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);var line=await reader.ReadLineAsync(timeout.Token);if(line==null)continue;LastRequest=line;string method=line.Split(' ')[0];int length=0;while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(timeout.Token))){if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);}if(length>0){if(length>65536)throw new IOException("fixture request too large");var request=new char[length];await reader.ReadBlockAsync(request.AsMemory(),timeout.Token);}byte[] payload=Encoding.UTF8.GetBytes(body(method));byte[] headers=Encoding.ASCII.GetBytes($"HTTP/1.1 {(method=="PROPFIND"?"207 Multi-Status":"200 OK")}\r\nContent-Length: {payload.Length}\r\nContent-Type: application/xml\r\nConnection: close\r\n\r\n");await stream.WriteAsync(headers,timeout.Token);await stream.WriteAsync(payload,timeout.Token);}});}
        public DavRemote Open()=>new(new("http","127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,"","","/"));
        public void Dispose(){stop.Cancel();listener.Stop();try{worker.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(stop.IsCancellationRequested){}finally{stop.Dispose();}}
    }
}
