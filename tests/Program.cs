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
            Test("filename and Unicode",Names);
            Test("long-path Internet zone and unsafe names",DownloadSecurity);
            Test("embedded resources and four locales",Resources);
            Test("DPAPI isolated round trip",Credentials);
            Test("SFTP private key authentication policy",PrivateKeys);
            Test("explicit proxy routing and credential isolation",ProxyRouting);
            Test("budget and unknown lengths",Budget);
            Test("concurrent capacity leases and archive cap",Reservations);
            Test("cache active reader and release",Cache);
            Test("safe move handle and cancellation",Move);
            Test("traffic payload accounting",Traffic);
            Test("transfer phases, events and snapshots",TransferEvents);
            Test("retry classification and commit boundary",FailurePolicy);
            Test("persistent download checkpoint and chunk ownership",Resume);
            Test("resume after terminated process",ResumeCrash);
            Test("invalid resume header preserves files",ResumeInvalidHeader);
            Test("chunk retries and resumed ownership",ChunkOwnership);
            Test("bounded recursive folder plan",Folders);
            Test("adaptive policy and retry ownership",Adaptive);
            Test("endpoint worker rotation",Endpoints);
            Test("MOTW and stable identity",FileOperationTests);
            Test("small file batching boundaries",SmallBatchTests);
            Test("small file shared queue and cancellation",SmallQueueTests);
            Test("packed extraction MOTW and cleanup",PackedExtraction);
            Test("client TAR writer retains complete archive",PackedUploadArchive);
            Test("pinned MOTW and no-overwrite handle commit",PinnedCommit);
            Test("server hash command and strict response parsing",HashCommands);
            Test("WebDAV loopback valid and hostile listings",DavListings);
            Test("WebDAV loopback bounded downloads",DavDownloads);
            Test("WebDAV PUT and MOVE loopback",DavUpload);
            Test("WebDAV diagnostics and upload pacing",DavDiagnostics);
        } finally { try { Directory.Delete(root,true); } catch(Exception e){failed++;Console.WriteLine("FAIL scratch cleanup: "+e.Message);} }
        Console.WriteLine($"{passed} passed, {failed} failed");return failed==0?0:1;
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
            Reject<System.ComponentModel.Win32Exception>(()=>SafeMove.RenameManagement(data.SafeFileHandle,final));
            Check(File.ReadAllText(final)=="occupied","overwrote destination");
            File.Delete(final);
            SafeMove.RenameManagement(data.SafeFileHandle,final);
        }
        Check(!File.Exists(temp)&&File.ReadAllText(final)=="fixture","wrong object committed");
        SecurityHardening.RequireInternetZone(final);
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
        Check(s.Endpoint(1,1).Host==s.Host,"primary first");
        Check(s.Endpoint(2,1).Host==s.SecondaryHost&&s.Endpoint(2,1).Port==2222,"secondary second");
        Check(s.Endpoint(1,2).Host==s.SecondaryHost,"retry rotates");
        Check(s.Endpoint(1,1).Fingerprint==s.Fingerprint,"primary pin");
        Check(s.Endpoint(2,1).Fingerprint=="secondary-pin"&&!s.Endpoint(2,1).Multi,"independent secondary pin, no recursive pool");
        Check((s with {SecondaryFingerprint=""}).Endpoint(2,1).Fingerprint=="","missing secondary pin never inherits primary");
        Check((s with {SecondaryHost=""}).Endpoint(2,1).Host==s.Host,"single endpoint");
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
    static void Bridge()
    {
        var expected=new Dictionary<string,string[]> { ["connection"]=["connect","chooseKey","disconnect","language","toggle","draftProtocol","forget","layout"], ["advanced"]=["advancedApply","advancedReset"], ["local"]=["manage","local","selection","nativeDrag","upload","download"], ["remote"]=["manage","remote","selection","nativeDrag","upload","download","pickUpload","saveDownload","externalDrop","dropError"], ["transfer"]=["cancel"], ["logs"]=[] };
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
        foreach(string locale in new[]{"zh-TW","en-GB","ja-JP","ca-ES"}) { I18n.Set(root,locale); Check(I18n.T("MS SFTP v1.5.2.0 已啟動").Contains("1.5.2.0"),locale); }
        I18n.Set(root,"zh-TW");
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
