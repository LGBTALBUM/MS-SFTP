using System.Security.Cryptography;
using Renci.SshNet;

namespace MsSftp;

internal static partial class TransferEngine
{
    // A conventional whole-file SHA-256, in file order, with bounded parallel readback.
    private static byte[] HashRemoteParallel(ServerSettings settings,SftpTransferSlot controls,string path,long size,int workers,TransferState state,CancellationToken ct)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        workers=Math.Clamp(workers,1,16);const int segment=1024*1024;
        var data=new byte[workers*segment];
        var readers=new (SftpClient? Client,Stream? Stream)[workers];long received=0;
        void Close(int i){try{readers[i].Stream?.Dispose();}catch{}try{readers[i].Client?.Dispose();}catch{}readers[i]=default;}
        try{
            // Recreate control independently from the previous payload/exec
            // session; both metadata checks may safely reconnect.
            if(size>1048576)controls.DropControl();
            var before=controls.ReadControl(c=>c.GetAttributes(path),state,ct);
            if(!before.IsRegularFile||before.Size!=size)throw new IOException(I18n.T("驗證讀取長度不符。"));
            if(size>1048576)controls.DropControl();
            for(long offset=0;offset<size;){
                ct.ThrowIfCancellationRequested();int length=(int)Math.Min(data.Length,size-offset);long begin=offset;
                var tasks=Enumerable.Range(0,(length-1)/segment+1).Select(i=>Task.Run(()=>{
                    int start=i*segment,need=Math.Min(segment,length-start);
                    for(int attempt=1;;attempt++)try{
                        ct.ThrowIfCancellationRequested();
                        if(readers[i].Client==null){if(ct.WaitHandle.WaitOne(100*i))ct.ThrowIfCancellationRequested();var c=settings.Connect();readers[i]=(c,null);readers[i]=(c,c.OpenRead(path));}
                        var stream=readers[i].Stream!;stream.Seek(begin+start,SeekOrigin.Begin);int got=0;
                        while(got<need){ct.ThrowIfCancellationRequested();int n=stream.Read(data,start+got,need-got);if(n<=0)throw new IOException(I18n.T("驗證讀取長度不符。"));got+=n;Interlocked.Add(ref received,n);Interlocked.Add(ref state.VerificationBytes,n);}
                        break;
                    }catch(Exception ex) when(TransferRecovery.CanRetry(ex,attempt,ct)){
                        Interlocked.Increment(ref state.RetryAttempts);Close(i);
                        state.Report(I18n.F("SHA-256 回讀連線 #{0:00} 重試 {1}/{2}。",i+1,attempt,TransferRecovery.Attempts-1),TransferEventKind.Retry);
                        if(ct.WaitHandle.WaitOne(TransferRecovery.Delay(attempt)))ct.ThrowIfCancellationRequested();
                    }
                })).ToArray();Task.WhenAll(tasks).GetAwaiter().GetResult();hash.AppendData(data,0,length);offset+=length;Interlocked.Exchange(ref state.VerificationDone,offset);
            }
            // Data readers have finished; free them before opening control.
            for(int i=0;i<workers;i++)Close(i);
            controls.ReadControl(c=>{
                using var end=c.OpenRead(path);end.Seek(size,SeekOrigin.Begin);
                var after=c.GetAttributes(path);
                if(end.ReadByte()!=-1||!after.IsRegularFile||after.Size!=size)
                    throw new IOException(I18n.T("驗證讀取長度不符。"));
                if(after.LastWriteTimeUtc!=before.LastWriteTimeUtc)
                    throw new IOException(I18n.T("遠端來源檔案在傳輸時變動。"));
                return true;
            },state,ct);
            return hash.GetHashAndReset();
        }finally{for(int i=0;i<workers;i++)Close(i);state.Report(I18n.F("SHA-256 回讀已接收 {0} 位元組。",Interlocked.Read(ref received)), TransferEventKind.Verification);}
    }

    private static byte[] Hash(Stream stream,long expected,CancellationToken ct,TransferState? state=null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[256 * 1024];
        long done=0;
        while(done<expected)
        {
            ct.ThrowIfCancellationRequested();
            int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,expected-done));
            if(n<=0)throw new IOException(I18n.T("驗證讀取長度不符。"));
            hash.AppendData(buffer,0,n);done+=n;if(state!=null)Interlocked.Exchange(ref state.VerificationDone,done);
        }
        ct.ThrowIfCancellationRequested();
        if(stream.Read(buffer,0,1)!=0)throw new IOException(I18n.T("驗證讀取長度不符。"));
        return hash.GetHashAndReset();
    }
}
