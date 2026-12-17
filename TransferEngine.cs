using System.Security.Cryptography;
using Renci.SshNet;

namespace MsSftp;

internal sealed class HostKeyException(string observed, string expected, Exception inner) : IOException(I18n.F("SSH Host Key 未驗證或已變更。預期：{0}；實際：{1}", expected, observed), inner)
{
    public string Observed { get; } = observed;
    public string Expected { get; } = expected;
}

internal sealed record ServerSettings(string Host, int Port, string User, string Password, string Fingerprint)
{
    public SftpClient Connect()
    {
        var client = new SftpClient(Host, Port, User, Password)
        {
            OperationTimeout = TimeSpan.FromSeconds(60),
            KeepAliveInterval = TimeSpan.FromSeconds(15),
            BufferSize = 128 * 1024
        };
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(20);
        string? observed = null;
        client.HostKeyReceived += (_, e) =>
        {
            observed = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = string.Equals(observed, Fingerprint, StringComparison.Ordinal);
        };
        try { client.Connect(); return client; }
        catch (Exception ex)
        {
            client.Dispose();
            if (observed != null && observed != Fingerprint)
                throw new HostKeyException(observed, Fingerprint, ex);
            throw;
        }
    }
}

internal sealed class WorkerState(int id)
{
    public int Id { get; } = id;
    public long WireBytes;
    public long InFlight;
    public volatile string Status = "Waiting";
}

internal sealed class TransferState(int workers)
{
    public WorkerState[] Workers { get; } = Enumerable.Range(1, workers).Select(i => new WorkerState(i)).ToArray();
    public long Total;
    public long Completed;
    public volatile string Phase = "Preparing";
    public System.Collections.Concurrent.ConcurrentQueue<string> Events { get; } = new();
}

internal static class TransferEngine
{
    public static string JoinRemote(string parent, string name) => parent.TrimEnd('/') + "/" + name;

    // One independent SSH transport per worker. No bind, WAN selection or SSH multiplexing.
    public static async Task RunAsync(ServerSettings settings, string local, string remote,
        bool upload, long chunkSize, bool verify, TransferState state, CancellationToken cancellation, FileStream? lockedSource = null, bool adaptive = true, bool serverHash = false, int verifyWorkers = 8)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = stop.Token;
        ct.ThrowIfCancellationRequested();
        using var control = settings.Connect();
        string suffix = ".ms-sftp-" + Guid.NewGuid().ToString("N") + ".part";
        string temp = (upload ? remote : local) + suffix;
        bool created = false, committed = false;
        FileStream? localHandle = null;
        try
        {
            long size;
            DateTime sourceTime;
            if (upload)
            {
                if (control.Exists(remote)) throw new IOException(I18n.T("遠端目的檔案已存在，不會覆寫。"));
                localHandle = lockedSource ?? new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
                size = localHandle.Length;
                sourceTime = lockedSource==null?File.GetLastWriteTimeUtc(local):default;
                if(verify&&serverHash){
                    // Check the server can hash this exact SFTP namespace before sending payload.
                    using(var empty=control.Open(temp,FileMode.CreateNew,FileAccess.Write)){created=true;}
                    state.Phase="SHA-256 server verification";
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
                if(size<0)throw new IOException(I18n.T("檔案大小超過傳輸預算或目的磁碟可用空間。"));
                TransferBudget.MaxForOutput(temp,size);
                sourceTime = attr.LastWriteTimeUtc;
                localHandle = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.RandomAccess);
                created = true;
                localHandle.SetLength(size);
                TransferBudget.CheckFloor(temp);
            }
            Interlocked.Exchange(ref state.Total, size);
            state.Phase = upload ? "Uploading" : "Downloading";
            long chunkCount = size == 0 ? 0 : (size - 1) / chunkSize + 1;
            var work = new ChunkWork(chunkCount);
            var gate = new object();
            int maxWorkers=(int)Math.Min(chunkCount,state.Workers.Length);
            var policy=new AdaptivePolicy(maxWorkers,adaptive);
            if(adaptive&&maxWorkers>0)TransferRecovery.ReportLimit(state,0,policy.Limit);
            long sampleBytes=0;var sampleTime=System.Diagnostics.Stopwatch.StartNew();
            void Sample(bool failed=false){
                long bytes=Interlocked.Read(ref state.Completed)+state.Workers.Sum(w=>Interlocked.Read(ref w.InFlight));double seconds=sampleTime.Elapsed.TotalSeconds;
                if(!failed&&seconds<5)return;
                int old=policy.Limit;policy.Observe(bytes-sampleBytes,seconds,failed);sampleBytes=bytes;sampleTime.Restart();
                TransferRecovery.ReportLimit(state,old,policy.Limit);
            }
            var handle = localHandle.SafeFileHandle;
            var tasks = state.Workers.Take(maxWorkers).Select(worker => Task.Run(async () =>
            {
                SftpClient? client = null;
                Stream? stream = null;
                byte[] buffer = new byte[256 * 1024];
                void Reset()
                {
                    try { stream?.Dispose(); } catch { }
                    try { client?.Dispose(); } catch { }
                    stream = null; client = null;
                }
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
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
                                    client = settings.Connect();
                                    stream = client.Open(upload ? temp : remote, FileMode.Open, upload ? FileAccess.Write : FileAccess.Read);
                                }
                                worker.Status = $"Chunk {index + 1}/{chunkCount}";
                                stream!.Seek(start, SeekOrigin.Begin);
                                long moved = 0;
                                while (moved < length)
                                {
                                    ct.ThrowIfCancellationRequested();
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
                                        RandomAccess.Write(handle, buffer.AsSpan(0, n), start + moved);
                                    }
                                    moved += n;
                                    Interlocked.Add(ref worker.WireBytes, n);
                                    Interlocked.Exchange(ref worker.InFlight, moved);
                                }
                                if (upload) stream.Flush();
                                Interlocked.Add(ref state.Completed, length);
                                Interlocked.Exchange(ref worker.InFlight, 0);
                                lock(gate){work.Complete();Sample();}
                            }
                            catch (Exception ex) when (item.Attempt < TransferRecovery.Attempts && !ct.IsCancellationRequested && TransferRecovery.Transient(ex))
                            {
                                Reset();
                                Interlocked.Exchange(ref worker.InFlight, 0);
                                worker.Status = $"Retry {item.Attempt}/{TransferRecovery.Attempts-1}";
                                state.Events.Enqueue(TransferRecovery.RetryMessage(worker.Id,index+1,item.Attempt,ex));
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
            state.Phase = "Validating";
            if (upload)
            {
                if (localHandle.Length != size || (lockedSource==null && File.GetLastWriteTimeUtc(local) != sourceTime)) throw new IOException(I18n.T("來源檔案在傳輸時變動。"));
                if (control.GetAttributes(temp).Size != size) throw new IOException(I18n.T("遠端暫存檔大小不符。"));
            }
            else
            {
                localHandle.Flush(true);
                var attr = control.GetAttributes(remote);
                if (attr.Size != size || attr.LastWriteTimeUtc != sourceTime) throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));
            }
            if (verify)
            {
                state.Phase = serverHash?"SHA-256 server verification":"SHA-256 verification (full remote read)";
                localHandle.Position = 0;
                byte[] a = Hash(localHandle, size, ct);
                if(!serverHash)state.Events.Enqueue(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size));
                byte[] b = serverHash?ServerHash.Sftp(settings,upload?temp:remote,ct):HashRemoteParallel(settings,control,upload?temp:remote,size,verifyWorkers,state,ct);
                if (!a.AsSpan().SequenceEqual(b)) throw new IOException(I18n.T("SHA-256 不一致，未提交檔案。"));
            }
            ct.ThrowIfCancellationRequested();
            if (upload)
            {
                if (control.Exists(remote)) throw new IOException(I18n.T("遠端目的檔案在傳輸時出現，取消提交。"));
                control.RenameFile(temp, remote); // standard SFTP rename, not POSIX overwrite
            }
            else
            {
                localHandle.Dispose(); localHandle = null;
                TransferBudget.CheckFloor(temp);
                SecurityHardening.MarkDownload(temp,state);
                File.Move(temp, local, overwrite: false);
            }
            committed = true;
            // For a destructive upload verify the final name, not only the temporary file.
            if(lockedSource!=null){
                if(!upload||!verify)throw new InvalidOperationException();
                lockedSource.Position=0;
                if(!serverHash)state.Events.Enqueue(I18n.F("完整 SHA-256 回讀：額外下載約 {0} 位元組。",size));
                if(!Hash(lockedSource,size,ct).AsSpan().SequenceEqual(serverHash?ServerHash.Sftp(settings,remote,ct):HashRemoteParallel(settings,control,remote,size,verifyWorkers,state,ct)))
                    throw new IOException(I18n.T("最終目的檔驗證失敗，來源保留。"));
            }
            state.Phase = "Completed";
        }
        finally
        {
            if(lockedSource==null)localHandle?.Dispose();
            if (created && !committed)
            {
                try
                {
                    if (upload) { if (control.Exists(temp)) control.DeleteFile(temp); }
                    else File.Delete(temp);
                }
                catch { state.Phase = "Incomplete; temporary file may remain: " + temp; }
            }
        }
    }

    // A conventional whole-file SHA-256, in file order, with bounded parallel readback.
    private static byte[] HashRemoteParallel(ServerSettings settings,SftpClient control,string path,long size,int workers,TransferState state,CancellationToken ct)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        workers=Math.Clamp(workers,1,16);const int segment=1024*1024;
        var data=new byte[workers*segment];
        var readers=new (SftpClient? Client,Stream? Stream)[workers];long received=0;
        void Close(int i){try{readers[i].Stream?.Dispose();}catch{}try{readers[i].Client?.Dispose();}catch{}readers[i]=default;}
        try{
            if(control.GetAttributes(path).Size!=size)throw new IOException(I18n.T("驗證讀取長度不符。"));
            for(long offset=0;offset<size;){
                ct.ThrowIfCancellationRequested();int length=(int)Math.Min(data.Length,size-offset);long begin=offset;
                var tasks=Enumerable.Range(0,(length-1)/segment+1).Select(i=>Task.Run(()=>{
                    int start=i*segment,need=Math.Min(segment,length-start);
                    for(int attempt=1;;attempt++)try{
                        ct.ThrowIfCancellationRequested();
                        if(readers[i].Client==null){if(ct.WaitHandle.WaitOne(100*i))ct.ThrowIfCancellationRequested();var c=settings.Connect();readers[i]=(c,null);readers[i]=(c,c.OpenRead(path));}
                        var stream=readers[i].Stream!;stream.Seek(begin+start,SeekOrigin.Begin);int got=0;
                        while(got<need){ct.ThrowIfCancellationRequested();int n=stream.Read(data,start+got,need-got);if(n<=0)throw new IOException(I18n.T("驗證讀取長度不符。"));got+=n;Interlocked.Add(ref received,n);}
                        break;
                    }catch(Exception ex) when(attempt<TransferRecovery.Attempts&&!ct.IsCancellationRequested&&TransferRecovery.Transient(ex)){Close(i);if(ct.WaitHandle.WaitOne(TransferRecovery.Delay(attempt)))ct.ThrowIfCancellationRequested();}
                })).ToArray();Task.WhenAll(tasks).GetAwaiter().GetResult();hash.AppendData(data,0,length);offset+=length;
            }
            using var end=control.OpenRead(path);end.Seek(size,SeekOrigin.Begin);if(end.ReadByte()!=-1||control.GetAttributes(path).Size!=size)throw new IOException(I18n.T("驗證讀取長度不符。"));
            return hash.GetHashAndReset();
        }finally{for(int i=0;i<workers;i++)Close(i);state.Events.Enqueue(I18n.F("SHA-256 回讀已接收 {0} 位元組。",Interlocked.Read(ref received)));}
    }

    private static byte[] Hash(Stream stream,long expected,CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[256 * 1024];
        long done=0;
        while(done<expected)
        {
            ct.ThrowIfCancellationRequested();
            int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,expected-done));
            if(n<=0)throw new IOException(I18n.T("驗證讀取長度不符。"));
            hash.AppendData(buffer,0,n);done+=n;
        }
        ct.ThrowIfCancellationRequested();
        if(stream.Read(buffer,0,1)!=0)throw new IOException(I18n.T("驗證讀取長度不符。"));
        return hash.GetHashAndReset();
    }
}
