using System.Security.Cryptography;
using Renci.SshNet;

namespace MsSftp;

internal static partial class TransferEngine
{
    sealed class ManualConnectionReset : Exception { }

    public static string JoinRemote(string parent, string name) => parent.TrimEnd('/') + "/" + name;

    // One independent SSH transport per worker. Adaptive configured-endpoint selection; no OS route changes or SSH multiplexing.
    public static async Task RunAsync(ServerSettings settings, string local, string remote,
        bool upload, long chunkSize, bool verify, TransferState state, CancellationToken cancellation, FileStream? lockedSource = null, bool adaptive = true, bool serverHash = false, int verifyWorkers = 8, bool resumeDownload = false,bool archiveVerifiedByHelper=false,SftpTransferSlot? slot=null,long maximumBytes=long.MaxValue,bool autoHash=false,Func<ServerDigestUnavailable,bool,VerificationDecision>? chooseVerification=null,EndpointRouting? routing=null,bool overwrite=false)
    {
        if(overwrite&&(lockedSource!=null||resumeDownload||archiveVerifiedByHelper))throw new ArgumentException("Overwrite is copy-only and not resumable");
        if(slot!=null && state.Workers.Length!=1)throw new ArgumentException("Slot requires one worker");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = stop.Token;
        ct.ThrowIfCancellationRequested();
        using var ownedControls = slot==null?new SftpTransferSlot(settings):null;
        var controls=slot??ownedControls!;
        string suffix = ".ms-sftp-" + Guid.NewGuid().ToString("N") + ".part";
        string temp = (upload ? remote : local) + suffix;
        bool created = false, committed = false;
        var commit = new CommitBoundary();
        FileStream? localHandle = null;
        DownloadResume? resume=null;
        TransferBudget.Reservation? reservation=null;
        string? marker=null; byte[]? challenge=null; bool markerCreated=false;
        string? replacedBackup=null;
        Action? cleanupReplacement=null;
        if(settings.Multi && !verify && !archiveVerifiedByHelper){
            verify=true;serverHash=false;
            state.Report(I18n.T("雙端點傳輸已自動啟用完整 SHA-256 驗證。"),TransferEventKind.Verification);
        }
        bool ChooseServer() => verify&&serverHash;
        byte[]? TryDigest(string path,long size,CancellationToken token,bool probe=false) =>
            VerificationPolicy.AttemptServer(ref serverHash,autoHash,
                ()=>ServerHash.Sftp(settings,path,token,probe,size),state,token,chooseVerification);
        byte[] RemoteDigest(string path,long size,CancellationToken token){
            if(ChooseServer()){
                // SSH exec has its own session; do not keep an idle SFTP
                // control channel alive throughout a potentially long hash.
                controls.DropControl();
                state.SetVerificationPhase(TransferPhase.ServerVerification,size);
                var digest=TryDigest(path,size,token);
                if(digest!=null)return digest;
            }
            state.SetVerificationPhase(TransferPhase.ReadbackVerification,size);
            state.Report(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size),TransferEventKind.Verification);
            return HashRemoteParallel(settings,controls,path,size,verifyWorkers,state,token);
        }
        try
        {
            long size;
            DateTime sourceTime;
            SafeMove.Identity sourceIdentity=default;
            FolderTransfer.CheckLocal(upload?local:Path.GetDirectoryName(local)!,!upload);
            controls.ReadControl(c=>{
                FolderTransfer.CheckRemote(c,upload?remote[..Math.Max(1,remote.LastIndexOf('/'))]:remote,upload,ct);
                if(upload)FolderTransfer.CheckRemoteDestination(c,remote,false,overwrite,ct);
                return true;
            },state,ct);
            if (upload)
            {
                localHandle = lockedSource ?? new FileStream(SafeMove.OpenManagement(local,false,false,readData:true),FileAccess.Read);
                size = localHandle.Length;
                TransferBudget.CheckMaximum(size,maximumBytes);
                TransferBudget.CheckStreamingSelection([size]);
                sourceIdentity=SafeMove.Identify(localHandle.SafeFileHandle);
                sourceTime=default;
                if(verify&&serverHash){
                    // Check the server can hash this exact SFTP namespace before sending payload.
                    using(var empty=controls.Control().Open(temp,FileMode.CreateNew,FileAccess.Write)){created=true;}
                    controls.DropControl();
                    state.SetPhase(TransferPhase.ServerVerification);
                    var digest=TryDigest(temp,0,ct,probe:true);
                    if(digest!=null&&!digest.AsSpan().SequenceEqual(SHA256.HashData(Array.Empty<byte>())))throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));
                    ct.ThrowIfCancellationRequested();
                    controls.ReadControl(c=>{
                        FolderTransfer.CheckRemote(c,temp,false,ct);
                        var staged=c.GetAttributes(temp);
                        if(!staged.IsRegularFile||staged.Size!=0)throw new IOException(I18n.T("遠端暫存檔大小不符。"));
                        return true;
                    },state,ct);
                    using var file=controls.Control().Open(temp,FileMode.Open,FileAccess.Write);file.SetLength(size);
                }else{
                    using var file=controls.Control().Open(temp,FileMode.CreateNew,FileAccess.Write);created=true;file.SetLength(size);
                }
            }
            else
            {
                FolderTransfer.CheckLocalDestination(local,false,overwrite);
                var attr = controls.ReadControl(c=>c.GetAttributes(remote),state,ct);
                if (!attr.IsRegularFile) throw new IOException(I18n.T("只支援一般檔案。"));
                size = attr.Size;
                TransferBudget.CheckMaximum(size,maximumBytes);
                sourceTime = attr.LastWriteTimeUtc;
                if(ChooseServer()){
                    // A read-only account cannot create a probe in the remote namespace.
                    // Probe the requested file only when small, otherwise do not silently
                    // read the entire large file twice on the server.
                    if(size<=1048576){
                        controls.DropControl();
                        state.SetPhase(TransferPhase.ServerVerification);
                        TryDigest(remote,size,ct,probe:true);
                    }else{
                        VerificationPolicy.AttemptServer(ref serverHash,autoHash,()=>{
                            try{_ = ServerHash.Command(remote);return Array.Empty<byte>();}
                            catch(IOException ex){throw new ServerDigestUnavailable(I18n.T("路徑不支援伺服器端摘要指令。"),ex);}
                        },state,ct,chooseVerification);
                        if(serverHash)state.Report(I18n.T("大型唯讀下載：伺服器摘要將於傳輸後執行，不預先重讀整檔。"),TransferEventKind.Verification);
                    }
                }
                if(resumeDownload&&DownloadResume.LocalSupported(local)&&DownloadResume.Supported(size==0?0:(size-1)/chunkSize+1)){
                    resume=new DownloadResume(local,DownloadResume.Identity(settings,local,remote,size,sourceTime,chunkSize),size,chunkSize);
                    temp=resume.Temp;localHandle=resume.Data;created=true;
                    if(resume.Existing){
                        long prior=resume.Completed.Sum(index=>Math.Min(chunkSize,size-index*chunkSize));
                        Interlocked.Exchange(ref state.Completed,prior);
                        state.Report(I18n.F("已恢復 {0} 位元組；提交前強制 SHA-256 驗證。",prior), TransferEventKind.Resume);
                        if(!verify)serverHash=false;
                        verify=true;
                    }
                }else{
                    if(resumeDownload)state.Report(I18n.T("此目的地或檔案不支援斷點續傳，改為一般下載。"));
                    reservation=TransferBudget.Reserve(temp,size);
                    localHandle = SafeMove.OpenResumeFile(temp,true);
                    created = true;
                    localHandle.SetLength(size);
                    TransferBudget.CheckFloor(temp);
                }
            }
            if(settings.Multi && upload){
                marker=temp+".route"; challenge=RandomNumberGenerator.GetBytes(32);
                using(var m=controls.Control().Open(marker,FileMode.CreateNew,FileAccess.Write)){markerCreated=true;m.Write(challenge);m.Flush();}
            }
            // Large jobs do not need a control connection while payload workers
            // own their streams. Small-file slots may retain theirs for reuse.
            if(slot==null)controls.DropControl();
            Interlocked.Exchange(ref state.Total, size);
            state.SetPhase(upload ? TransferPhase.Uploading : TransferPhase.Downloading);
            long chunkCount = size == 0 ? 0 : (size - 1) / chunkSize + 1;
            var work = new ChunkWork(chunkCount,resume?.Completed);
            var routes=routing??new EndpointRouting(settings.Multi);
            state.MultiPath=settings.Multi;
            var gate = new object();
            int maxWorkers=(int)Math.Min(chunkCount,state.Workers.Length);
            var policy=new AdaptivePolicy(maxWorkers,adaptive);
            if(adaptive&&maxWorkers>0)TransferRecovery.ReportLimit(state,0,policy.Limit);
            int sampledGeneration=state.ResetGeneration;
            long sampleBytes=Interlocked.Read(ref state.Completed);var sampleTime=System.Diagnostics.Stopwatch.StartNew();
            void Sample(bool failed=false){
                long bytes=Interlocked.Read(ref state.Completed)+state.Workers.Sum(w=>Interlocked.Read(ref w.InFlight));double seconds=sampleTime.Elapsed.TotalSeconds;
                if(sampledGeneration!=state.ResetGeneration){
                    sampledGeneration=state.ResetGeneration;int priorLimit=policy.Limit;policy.Rebaseline();TransferRecovery.ReportLimit(state,priorLimit,policy.Limit);sampleBytes=bytes;sampleTime.Restart();
                    if(!failed)return;
                    seconds=0;
                }
                if(!failed&&seconds<5)return;
                int old=policy.Limit;policy.Observe(bytes-sampleBytes,seconds,failed);sampleBytes=bytes;sampleTime.Restart();
                TransferRecovery.ReportLimit(state,old,policy.Limit);
            }
            var handle = localHandle.SafeFileHandle;
            var tasks = state.Workers.Take(maxWorkers).Select(worker => Task.Run(async () =>
            {
                int generation=state.ResetGeneration;
                int connectedPath=-1, preferred=slot?.PreferredRoute??-1, failedPath=-1;
                bool staggered=false;
                SftpClient? client = null;
                Stream? stream = null;
                byte[] buffer = new byte[256 * 1024];
                void Reset(bool discard=false)
                {
                    try { stream?.Dispose(); } catch { }
                    if(slot==null){try { client?.Dispose(); } catch { }}
                    else if(discard)slot.DropData();
                    stream = null; client = null; connectedPath=-1;
                }
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        // Only the owning worker closes its connection, after current I/O returns.
                        int requestedGeneration=state.ResetGeneration;
                        if(generation!=requestedGeneration){Reset(discard:true);generation=requestedGeneration;}
                        (long Index,int Attempt) item=default;bool got=false, done=false;
                        lock(gate){Sample();done=work.Done;if(!done&&worker.Id<=policy.Limit)got=work.TryTake(out item);}
                        if(done)break;
                        if(!got){bool retire;lock(gate)retire=worker.Id>policy.Limit;if(retire)Reset();worker.Status="Waiting";await Task.Delay(200,ct).ConfigureAwait(false);continue;}
                        long index=item.Index;
                        if(!upload)TransferBudget.CheckFloor(temp);
                        long start = index * chunkSize;
                        long length = Math.Min(chunkSize, size - start);
                        
                        {
                            ct.ThrowIfCancellationRequested();
                            using var route=routes.Acquire(preferred,failedPath);
                            failedPath=-1;preferred=route.Index;
                            worker.ActivePath=settings.Multi?route.Index+1:0;
                            try
                            {
                                if(client!=null&&connectedPath!=route.Index)Reset(discard:true);
                                if (client == null)
                                {
                                    worker.Status = "Connecting";
                                    if(!staggered){
                                        await Task.Delay(Math.Min(2000,150*(worker.Id-1)),ct).ConfigureAwait(false);
                                        staggered=true;
                                    }
                                    var endpoint=settings.Endpoint(route.Index);
                                    client = slot?.Data(endpoint)??endpoint.Connect();
                                    if(settings.Multi){
                                        FolderTransfer.CheckRemote(client,upload?temp:remote,false,ct);
                                        if(upload){using var m=client.Open(marker!,FileMode.Open,FileAccess.Read);byte[] observed=new byte[32];m.ReadExactly(observed);if(!observed.AsSpan().SequenceEqual(challenge!)||m.ReadByte()!=-1)throw new IOException(I18n.T("Endpoint namespace mismatch"));}
                                        else {var a=client.GetAttributes(remote);if(!a.IsRegularFile||a.Size!=size||a.LastWriteTimeUtc!=sourceTime)throw new IOException(I18n.T("Endpoint source mismatch"));}
                                    }
                                    worker.Endpoint=endpoint.Host+":"+endpoint.Port;
                                    connectedPath=route.Index;
                                    if(slot!=null)slot.PreferredRoute=route.Index;
                                    stream = client.Open(upload ? temp : remote, FileMode.Open, upload ? FileAccess.Write : FileAccess.Read);
                                }
                                worker.Status = $"Chunk {index + 1}/{chunkCount}"+(settings.Multi?" · "+worker.Endpoint:"");
                                var payloadTime=System.Diagnostics.Stopwatch.StartNew();
                                stream!.Seek(start, SeekOrigin.Begin);
                                long moved = 0;
                                while (moved < length)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    if(generation!=state.ResetGeneration)throw new ManualConnectionReset();
                                    int count = (int)Math.Min(buffer.Length, length - moved);
                                    int n;
                                    if (upload)
                                    {
                                        n = RandomAccess.Read(handle, buffer.AsSpan(0, count), start + moved);
                                        if (n == 0) throw new EndOfStreamException(I18n.T("本機來源檔案提前結束。"));
                                        stream.Write(buffer, 0, n);
                                    }
                                    else
                                    {
                                        n = stream.Read(buffer, 0, count);
                                        if (n == 0) throw new EndOfStreamException(I18n.T("遠端來源檔案提前結束。"));
                                        Interlocked.Add(ref worker.WireBytes, n);
                                        if(settings.Multi)Interlocked.Add(ref state.PathBytes[route.Index],n);
                                        if(item.Attempt>1) Interlocked.Add(ref state.RetryPayloadBytes,n);
                                        RandomAccess.Write(handle, buffer.AsSpan(0, n), start + moved);
                                    }
                                    moved += n;
                                    if(upload){Interlocked.Add(ref worker.WireBytes, n);if(settings.Multi)Interlocked.Add(ref state.PathBytes[route.Index],n);if(item.Attempt>1) Interlocked.Add(ref state.RetryPayloadBytes,n);}
                                    Interlocked.Exchange(ref worker.InFlight, moved);
                                }
                                if (upload) stream.Flush();
                                lock(gate){
                                    resume?.Record(index);
                                    Interlocked.Add(ref state.Completed,length);
                                    Interlocked.Exchange(ref worker.InFlight,0);
                                    work.Complete();Sample();
                                }
                                route.Success(length,payloadTime.Elapsed.TotalSeconds);
                            }
                            catch (ManualConnectionReset)
                            {
                                route.Dispose();worker.ActivePath=0;
                                Reset(discard:true);generation=state.ResetGeneration;
                                Interlocked.Exchange(ref worker.InFlight,0);
                                lock(gate){work.Requeue(item);}
                            }
                            catch (Exception ex) when (TransferRecovery.CanRetry(ex, item.Attempt, ct))
                            {
                                route.Failure();failedPath=route.Index;worker.ActivePath=0;
                                Interlocked.Increment(ref state.RetryAttempts);
                                Reset(discard:true);
                                Interlocked.Exchange(ref worker.InFlight, 0);
                                worker.Status = $"Retry {item.Attempt}/{TransferRecovery.Attempts-1}";
                                state.Report(TransferRecovery.RetryMessage(worker.Id,index+1,item.Attempt,ex), TransferEventKind.Retry);
                                lock(gate){Sample(true);}
                                await Task.Delay(TransferRecovery.Delay(item.Attempt),ct).ConfigureAwait(false);
                                lock(gate){work.Retry(item);}
                            }
                            finally {worker.ActivePath=0;}
                        }
                    }
                    worker.Status = "Done";
                }
                catch
                {
                    worker.Status = ct.IsCancellationRequested ? "Cancelled" : "Failed";
                    stop.Cancel();
                    throw;
                }
                finally { Reset(); Interlocked.Exchange(ref worker.InFlight, 0); }
            })).ToArray();
            // All workers have exited and closed their handles before validation/rename.
            var all = Task.WhenAll(tasks);
            try { await all.ConfigureAwait(false); }
            catch when (all.Exception != null)
            {
                throw all.Exception.Flatten().InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) ?? all.Exception;
            }
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref state.Completed) != size) throw new IOException(I18n.T("已完成區塊長度不符。"));
            state.SetPhase(TransferPhase.Validating);
            if (upload)
            {
                if (localHandle.Length != size || SafeMove.Identify(localHandle.SafeFileHandle)!=sourceIdentity) throw new IOException(I18n.T("來源檔案在傳輸時變動。"));
                var staged=controls.ReadControl(c=>c.GetAttributes(temp),state,ct);
                if (!staged.IsRegularFile || staged.Size != size) throw new IOException(I18n.T("遠端暫存檔大小不符。"));
            }
            else
            {
                localHandle.Flush(true);
                var attr = controls.ReadControl(c=>c.GetAttributes(remote),state,ct);
                if (!attr.IsRegularFile || attr.Size != size || attr.LastWriteTimeUtc != sourceTime) {resume?.Reset();throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));}
            }
            if (verify)
            {
                state.SetVerificationPhase(TransferPhase.LocalVerification,size);
                // Mandatory verification cannot be skipped, including two-endpoint
                // transfers and recovered downloads. Upload preflight is outside this scope.
                bool optional=state.AllowSkip && !settings.Multi && lockedSource==null && !resumeDownload && !archiveVerifiedByHelper && slot==null;
                state.BeginOptionalVerification(optional);
                using var verificationStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                await using var watch=optional?new System.Threading.Timer(_=>{if(state.SkipRequested)verificationStop.Cancel();},null,0,100):null;
                try {
                    var vct=verificationStop.Token;
                    localHandle.Position = 0;
                    byte[] a = Hash(localHandle, size, vct,state);
                    byte[] b = RemoteDigest(upload?temp:remote,size,vct);
                    // A known digest mismatch must never be converted to a skip.
                    if (!a.AsSpan().SequenceEqual(b)) {resume?.Reset();throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));}
                }
                catch(OperationCanceledException) when(optional&&state.SkipRequested&&verificationStop.IsCancellationRequested&&!ct.IsCancellationRequested){
                    state.MarkVerificationSkipped();
                    state.Report(I18n.T("使用者跳過 SHA-256 驗證；完整性未經驗證。"),TransferEventKind.Verification);
                }
                finally { state.EndOptionalVerification(); }
            }
            ct.ThrowIfCancellationRequested();
            FolderTransfer.CheckLocal(upload?local:Path.GetDirectoryName(local)!,!upload);
            if (upload)
            {
                // Retry only read-only precommit checks, not the rename itself.
                var (commitControl,replaceDestination)=controls.ReadControl(c=>{
                    FolderTransfer.CheckRemote(c,remote[..Math.Max(1,remote.LastIndexOf('/'))],true,ct);
                    FolderTransfer.CheckRemote(c,temp,false,ct);
                    var staged=c.GetAttributes(temp);
                    if(!staged.IsRegularFile||staged.Size!=size)throw new IOException(I18n.T("遠端暫存檔大小不符。"));
                    bool exists=FolderTransfer.CheckRemoteDestination(c,remote,false,overwrite,ct);
                    return (c,exists);
                },state,ct);
                commit.Begin(ct);
                try{
                    commitControl.RenameFile(temp,remote,replaceDestination); // no retry
                }catch(NotSupportedException ex) when(replaceDestination&&
                    ex.Message=="Extension method posix-rename@openssh.com currently not supported by the server."){
                    // SSH.NET 2026.0.1 throws this exact exception before SendRequest.
                    // No rename was sent. Do not apply this fallback to timeouts,
                    // disconnects, permission errors or other uncertain outcomes.
                    commit=new CommitBoundary();
                    ct.ThrowIfCancellationRequested();
                    FolderTransfer.CheckRemote(commitControl,temp,false,ct);
                    if(commitControl.GetAttributes(temp).Size!=size)
                        throw new IOException(I18n.T("遠端暫存檔大小不符。"));
                    bool stillExists=FolderTransfer.CheckRemoteDestination(commitControl,remote,false,true,ct);
                    if(stillExists){
                        string backup=remote+".ms-sftp-"+Guid.NewGuid().ToString("N")+".bak";
                        FolderTransfer.CheckRemoteDestination(commitControl,backup,false,false,ct);
                        state.Report(I18n.F("伺服器不支援原子覆寫，改用相容模式。原檔備份：{0}",backup),TransferEventKind.Cleanup);
                        var original=commitControl.GetAttributes(remote);
                        if(!original.IsRegularFile)throw new IOException(I18n.T("只支援一般檔案。"));
                        commit.Begin(ct);
                        replacedBackup=backup;
                        // Both standard renames use initially absent destinations.
                        // Do not remove the backup until replacement is confirmed.
                        commitControl.RenameFile(remote,backup);
                        FolderTransfer.CheckRemote(commitControl,backup,false,ct);
                        FolderTransfer.CheckRemoteDestination(commitControl,remote,false,false,ct);
                        FolderTransfer.CheckRemote(commitControl,temp,false,ct);
                        var staged=commitControl.GetAttributes(temp);
                        if(!staged.IsRegularFile||staged.Size!=size)
                            throw new IOException(I18n.T("遠端暫存檔大小不符。"));
                        ct.ThrowIfCancellationRequested();
                        commitControl.RenameFile(temp,remote);
                        cleanupReplacement=()=>{
                            // Cleanup is best effort, on this same connection only.
                            // Compare listings against the two pre-rename snapshots.
                            // Do not act on a changed path, symlink or directory.
                            string parent=remote[..Math.Max(1,remote.LastIndexOf('/'))];
                            FolderTransfer.CheckRemote(commitControl,parent,true,ct);
                            var matches=FolderTransfer.RemoteEntries(commitControl,parent,ct)
                                .Where(e=>e.FullName==remote||e.FullName==backup).ToList();
                            var destination=matches.Where(e=>e.FullName==remote).ToList();
                            var saved=matches.Where(e=>e.FullName==backup).ToList();
                            if(destination.Count!=1||saved.Count!=1||
                                !destination[0].IsRegularFile||destination[0].IsSymbolicLink||
                                !saved[0].IsRegularFile||saved[0].IsSymbolicLink||
                                destination[0].Length!=staged.Size||destination[0].LastWriteTimeUtc!=staged.LastWriteTimeUtc||
                                saved[0].Length!=original.Size||saved[0].LastWriteTimeUtc!=original.LastWriteTimeUtc)
                                throw new IOException("Backup cleanup identity check failed.");
                            ct.ThrowIfCancellationRequested();
                            // ISftpFile.Delete sends REMOVE for this regular file
                            // without resolving its final component through REALPATH.
                            // No retry, wildcard, or recursive deletion.
                            saved[0].Delete();
                        };
                    }else{
                        commit.Begin(ct);
                        commitControl.RenameFile(temp,remote);
                    }
                }
            }
            else
            {
                var latest=controls.ReadControl(c=>{
                    FolderTransfer.CheckRemote(c,remote,false,ct);
                    return c.GetAttributes(remote);
                },state,ct);
                if(!latest.IsRegularFile||latest.Size!=size||latest.LastWriteTimeUtc!=sourceTime){
                    resume?.Reset();throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));
                }
                TransferBudget.CheckFloor(temp);
                using var zone=SecurityHardening.MarkPinnedDownload(temp,localHandle);
                bool replaceDestination=FolderTransfer.CheckLocalDestination(local,false,overwrite);
                commit.Begin(ct);
                SafeMove.RenameManagement(localHandle.SafeFileHandle,Path.GetFullPath(local),replaceDestination);
            }
            commit.Confirm();
            committed = true;
            if(replacedBackup!=null){
                try{
                    if(cleanupReplacement==null)throw new InvalidOperationException();
                    cleanupReplacement();
                    state.Report(I18n.T("覆寫完成，本次備份已自動清理。"));
                }catch{
                    // The upload was committed; a cleanup failure must not fail
                    // the queue or retry a DELETE with an uncertain result.
                    state.Report(I18n.F("覆寫完成，但備份清理未確認，請檢查：{0}",replacedBackup),TransferEventKind.Cleanup);
                }
            }
            resume?.Finish();
            // For a destructive upload verify the final name, not only the temporary file.
            if(lockedSource!=null){
                if(!upload||!verify)throw new InvalidOperationException();
                lockedSource.Position=0;
                state.SetVerificationPhase(TransferPhase.LocalVerification,size);
                if(!Hash(lockedSource,size,ct,state).AsSpan().SequenceEqual(RemoteDigest(remote,size,ct)))
                    throw new IOException(I18n.T("最終目的檔驗證失敗，來源保留。"));
            }
            state.SetPhase(TransferPhase.Completed);
        }
        catch(Exception ex)
        {
            state.RecordFailure(ex);
            throw;
        }
        finally
        {
            if(commit.Uncertain){
                CommitBoundary.ReportUncertain(state, upload?remote:local, temp);
                if(replacedBackup!=null)state.Report(I18n.F("相容覆寫未確認，請一併檢查原檔備份：{0}",replacedBackup),TransferEventKind.Cleanup);
            }
            if(markerCreated)try{ct.ThrowIfCancellationRequested();controls.Control().DeleteFile(marker!);}catch{state.Report(I18n.F("Endpoint probe may remain: {0}",marker??"" ),TransferEventKind.Cleanup);}
            if(resume!=null){
                resume.Dispose();
                if(!committed)state.Report(I18n.F("續傳暫存已保留：{0}",temp),TransferEventKind.Cleanup);
            }
            bool removedLocal=false;
            if(created&&!committed&&!commit.Started&&resume==null&&!upload&&localHandle!=null){
                try{SafeMove.DeleteSource(localHandle,CancellationToken.None);localHandle=null;removedLocal=true;}
                catch{state.Report(I18n.T("暫存檔可能仍存在：")+temp, TransferEventKind.Cleanup);}
            }
            if(lockedSource==null)localHandle?.Dispose();
            reservation?.Dispose();
            if (created && !committed && !commit.Started && resume==null)
            {
                if(upload){
                    // A server may still be writing after a timeout or cancellation.
                    state.SetPhase(TransferPhase.Incomplete, temp);
                    state.Report(I18n.T("暫存檔可能仍存在：")+temp,TransferEventKind.Cleanup);
                }
                else if(!removedLocal&&localHandle==null)state.Report(I18n.T("暫存檔可能仍存在：")+temp, TransferEventKind.Cleanup);
            }
        }
    }
}
