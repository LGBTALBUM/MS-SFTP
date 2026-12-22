using System.Security.Cryptography;
using Renci.SshNet;

namespace MsSftp;

internal static partial class TransferEngine
{
    sealed class ManualConnectionReset : Exception { }

    public static string JoinRemote(string parent, string name) => parent.TrimEnd('/') + "/" + name;

    // One independent SSH transport per worker. No bind, WAN selection or SSH multiplexing.
    public static async Task RunAsync(ServerSettings settings, string local, string remote,
        bool upload, long chunkSize, bool verify, TransferState state, CancellationToken cancellation, FileStream? lockedSource = null, bool adaptive = true, bool serverHash = false, int verifyWorkers = 8, bool resumeDownload = false,bool archiveVerifiedByHelper=false,int workerOffset=0,SftpTransferSlot? slot=null,long maximumBytes=long.MaxValue)
    {
        if(slot!=null && state.Workers.Length!=1)throw new ArgumentException("Slot requires one worker");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = stop.Token;
        ct.ThrowIfCancellationRequested();
        using var ownedControl = slot==null?settings.Connect():null;
        var control=slot?.Control()??ownedControl!;
        string suffix = ".ms-sftp-" + Guid.NewGuid().ToString("N") + ".part";
        string temp = (upload ? remote : local) + suffix;
        bool created = false, committed = false;
        var commit = new CommitBoundary();
        FileStream? localHandle = null;
        DownloadResume? resume=null;
        TransferBudget.Reservation? reservation=null;
        string? marker=null; byte[]? challenge=null; bool markerCreated=false;
        if(settings.Multi && !verify && !archiveVerifiedByHelper)
            throw new IOException(I18n.T("雙端點傳輸需要啟用 SHA-256 驗證。"));
        try
        {
            long size;
            DateTime sourceTime;
            FolderTransfer.CheckLocal(upload?local:Path.GetDirectoryName(local)!,!upload);
            FolderTransfer.CheckRemote(control,upload?remote[..Math.Max(1,remote.LastIndexOf('/'))]:remote,upload,ct);
            if (upload)
            {
                if (FolderTransfer.RemoteExists(control,remote,ct)) throw new IOException(I18n.T("遠端目的檔案已存在，不會覆寫。"));
                localHandle = lockedSource ?? new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
                size = localHandle.Length;
                TransferBudget.CheckMaximum(size,maximumBytes);
                TransferBudget.CheckStreamingSelection([size]);
                sourceTime = lockedSource==null?File.GetLastWriteTimeUtc(local):default;
                if(verify&&serverHash){
                    // Check the server can hash this exact SFTP namespace before sending payload.
                    using(var empty=control.Open(temp,FileMode.CreateNew,FileAccess.Write)){created=true;}
                    state.SetPhase(TransferPhase.ServerVerification);
                    if(!ServerHash.Sftp(settings,temp,ct,probe:true).AsSpan().SequenceEqual(SHA256.HashData(Array.Empty<byte>())))throw new IOException(I18n.T(ServerHash.Unsupported));
                    using var file=control.Open(temp,FileMode.Open,FileAccess.Write);file.SetLength(size);
                }else{
                    using var file=control.Open(temp,FileMode.CreateNew,FileAccess.Write);created=true;file.SetLength(size);
                }
            }
            else
            {
                if (File.Exists(local) || Directory.Exists(local)) throw new IOException(I18n.T("本機目的檔案已存在，不會覆寫。"));
                var attr = control.GetAttributes(remote);
                if (!attr.IsRegularFile) throw new IOException(I18n.T("只支援一般檔案。"));
                size = attr.Size;
                TransferBudget.CheckMaximum(size,maximumBytes);
                sourceTime = attr.LastWriteTimeUtc;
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
                using(var m=control.Open(marker,FileMode.CreateNew,FileAccess.Write)){markerCreated=true;m.Write(challenge);m.Flush();}
            }
            Interlocked.Exchange(ref state.Total, size);
            state.SetPhase(upload ? TransferPhase.Uploading : TransferPhase.Downloading);
            long chunkCount = size == 0 ? 0 : (size - 1) / chunkSize + 1;
            var work = new ChunkWork(chunkCount,resume?.Completed);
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
                SftpClient? client = null;
                Stream? stream = null;
                byte[] buffer = new byte[256 * 1024];
                void Reset(bool discard=false)
                {
                    try { stream?.Dispose(); } catch { }
                    if(slot==null){try { client?.Dispose(); } catch { }}
                    else if(discard)slot.DropData();
                    stream = null; client = null;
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
                            try
                            {
                                if (client == null)
                                {
                                    worker.Status = "Connecting";
                                    await Task.Delay(Math.Min(2000,150*(worker.Id-1)),ct).ConfigureAwait(false);
                                    var endpoint=settings.Endpoint(worker.Id+workerOffset,item.Attempt);
                                    client = slot?.Data(endpoint)??endpoint.Connect();
                                    if(settings.Multi){
                                        FolderTransfer.CheckRemote(client,upload?temp:remote,false,ct);
                                        if(upload){using var m=client.Open(marker!,FileMode.Open,FileAccess.Read);byte[] observed=new byte[32];m.ReadExactly(observed);if(!observed.AsSpan().SequenceEqual(challenge!)||m.ReadByte()!=-1)throw new IOException(I18n.T("Endpoint namespace mismatch"));}
                                        else {var a=client.GetAttributes(remote);if(!a.IsRegularFile||a.Size!=size||a.LastWriteTimeUtc!=sourceTime)throw new IOException(I18n.T("Endpoint source mismatch"));}
                                    }
                                    worker.Endpoint=endpoint.Host+":"+endpoint.Port;
                                    stream = client.Open(upload ? temp : remote, FileMode.Open, upload ? FileAccess.Write : FileAccess.Read);
                                }
                                worker.Status = $"Chunk {index + 1}/{chunkCount}"+(settings.Multi?" · "+worker.Endpoint:"");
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
                                        if(item.Attempt>1) Interlocked.Add(ref state.RetryPayloadBytes,n);
                                        RandomAccess.Write(handle, buffer.AsSpan(0, n), start + moved);
                                    }
                                    moved += n;
                                    if(upload){Interlocked.Add(ref worker.WireBytes, n);if(item.Attempt>1) Interlocked.Add(ref state.RetryPayloadBytes,n);}
                                    Interlocked.Exchange(ref worker.InFlight, moved);
                                }
                                if (upload) stream.Flush();
                                lock(gate){
                                    resume?.Record(index);
                                    Interlocked.Add(ref state.Completed,length);
                                    Interlocked.Exchange(ref worker.InFlight,0);
                                    work.Complete();Sample();
                                }
                            }
                            catch (ManualConnectionReset)
                            {
                                Reset(discard:true);generation=state.ResetGeneration;
                                Interlocked.Exchange(ref worker.InFlight,0);
                                lock(gate){work.Requeue(item);}
                            }
                            catch (Exception ex) when (TransferRecovery.CanRetry(ex, item.Attempt, ct))
                            {
                                Interlocked.Increment(ref state.RetryAttempts);
                                Reset(discard:true);
                                Interlocked.Exchange(ref worker.InFlight, 0);
                                worker.Status = $"Retry {item.Attempt}/{TransferRecovery.Attempts-1}";
                                state.Report(TransferRecovery.RetryMessage(worker.Id,index+1,item.Attempt,ex), TransferEventKind.Retry);
                                lock(gate){Sample(true);}
                                await Task.Delay(TransferRecovery.Delay(item.Attempt),ct).ConfigureAwait(false);
                                lock(gate){work.Retry(item);}
                            }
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
                if (localHandle.Length != size || (lockedSource==null && File.GetLastWriteTimeUtc(local) != sourceTime)) throw new IOException(I18n.T("來源檔案在傳輸時變動。"));
                if (control.GetAttributes(temp).Size != size) throw new IOException(I18n.T("遠端暫存檔大小不符。"));
            }
            else
            {
                localHandle.Flush(true);
                var attr = control.GetAttributes(remote);
                if (!attr.IsRegularFile || attr.Size != size || attr.LastWriteTimeUtc != sourceTime) {resume?.Reset();throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));}
            }
            if (verify)
            {
                state.SetPhase(serverHash ? TransferPhase.ServerVerification : TransferPhase.ReadbackVerification);
                // Mandatory verification cannot be skipped, including two-endpoint
                // transfers and recovered downloads. Upload preflight is outside this scope.
                bool optional=state.AllowSkip && !settings.Multi && lockedSource==null && !resumeDownload && !archiveVerifiedByHelper && slot==null;
                state.BeginOptionalVerification(optional);
                using var verificationStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                await using var watch=optional?new System.Threading.Timer(_=>{if(state.SkipRequested)verificationStop.Cancel();},null,0,100):null;
                try {
                    var vct=verificationStop.Token;
                    localHandle.Position = 0;
                    byte[] a = Hash(localHandle, size, vct);
                    if(!serverHash)state.Report(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size), TransferEventKind.Verification);
                    byte[] b = serverHash?ServerHash.Sftp(settings,upload?temp:remote,vct):HashRemoteParallel(settings,control,upload?temp:remote,size,verifyWorkers,state,vct);
                    // A known digest mismatch must never be converted to a skip.
                    if (!a.AsSpan().SequenceEqual(b)) {resume?.Reset();throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));}
                }
                catch(OperationCanceledException) when(optional&&state.SkipRequested&&verificationStop.IsCancellationRequested&&!ct.IsCancellationRequested){
                    state.MarkVerificationSkipped();
                    state.Report(I18n.T("使用者跳過 SHA-256 驗證；完整性未經驗證。"),TransferEventKind.Verification);
                }
                finally { state.EndOptionalVerification(); }
                if(!upload){var latest=control.GetAttributes(remote);if(!latest.IsRegularFile||latest.Size!=size||latest.LastWriteTimeUtc!=sourceTime){resume?.Reset();throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));}}
            }
            ct.ThrowIfCancellationRequested();
            FolderTransfer.CheckLocal(upload?local:Path.GetDirectoryName(local)!,!upload);
            FolderTransfer.CheckRemote(control,upload?remote[..Math.Max(1,remote.LastIndexOf('/'))]:remote,upload,ct);
            if (upload)
            {
                if (FolderTransfer.RemoteExists(control,remote,ct)) throw new IOException(I18n.T("遠端目的檔案在傳輸時出現，取消提交。"));
                commit.Begin(ct);
                control.RenameFile(temp, remote); // standard SFTP rename, not POSIX overwrite
            }
            else
            {
                TransferBudget.CheckFloor(temp);
                using var zone=SecurityHardening.MarkPinnedDownload(temp,localHandle);
                commit.Begin(ct);
                SafeMove.RenameManagement(localHandle.SafeFileHandle,Path.GetFullPath(local));
            }
            commit.Confirm();
            committed = true;
            resume?.Finish();
            // For a destructive upload verify the final name, not only the temporary file.
            if(lockedSource!=null){
                if(!upload||!verify)throw new InvalidOperationException();
                lockedSource.Position=0;
                if(!serverHash)state.Report(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size), TransferEventKind.Verification);
                if(!Hash(lockedSource,size,ct).AsSpan().SequenceEqual(serverHash?ServerHash.Sftp(settings,remote,ct):HashRemoteParallel(settings,control,remote,size,verifyWorkers,state,ct)))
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
            if(commit.Uncertain)CommitBoundary.ReportUncertain(state, upload?remote:local, temp);
            if(markerCreated)try{control.DeleteFile(marker!);}catch{state.Report(I18n.F("Endpoint probe may remain: {0}",marker??"" ),TransferEventKind.Cleanup);}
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
