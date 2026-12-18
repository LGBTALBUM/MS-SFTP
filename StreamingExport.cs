using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Renci.SshNet;
using Entry = MsSftp.MainForm.Entry;

namespace MsSftp;

// One shared, bounded window per drag (not per stream or Clone). Offsets are 64-bit.
// A window is published only after all its independent TCP workers succeed.
internal sealed class StreamingExport : IDisposable
{
    internal sealed class Reader(Stream stream, IDisposable? owner, Action validate) : IDisposable
    {
        internal Stream Stream => stream;
        internal void Validate()=>validate();
        public void Dispose(){try{stream.Dispose();}finally{owner?.Dispose();}}
    }
    readonly Entry[] entries;
    readonly Func<Entry,Reader> open;
    readonly CancellationToken ct;
    readonly Action<TransferState,int> start;
    readonly Action<TransferState> finish;
    readonly object gate=new();
    readonly Reader?[] readers;
    readonly int segment, capacity;
    readonly bool adaptive;
    AdaptivePolicy? policy;
    byte[]? buffer;
    int current=-1, windowLength;
    long windowStart=-1;
    bool closed;
    TransferState? state;
    internal int Capacity=>capacity;
    internal StreamingExport(Entry[] entries,Func<Entry,Reader> open,int workers,int chunkMiB,CancellationToken ct,
        Action<TransferState,int> start,Action<TransferState> finish,bool adaptive=false)
    {
        this.entries=entries;this.open=open;this.ct=ct;this.start=start;this.finish=finish;this.adaptive=adaptive;
        workers=Math.Clamp(workers,1,16);readers=new Reader?[workers];
        segment=Math.Min(Math.Clamp(chunkMiB,1,8)*1048576,64*1048576/workers);
        capacity=segment*workers;
    }
    internal static Reader OpenSftp(ServerSettings settings,Entry entry)
    {
        var c=settings.Connect();Stream? stream=null;
        try{
            void Validate(){var a=c.GetAttributes(entry.Path);if(!a.IsRegularFile||a.Size!=entry.Size||(entry.Modified is {} m&&a.LastWriteTimeUtc!=m.UtcDateTime))throw new IOException(I18n.T("來源檔案在傳輸時變動。"));}
            FolderTransfer.CheckRemote(c,entry.Path,false,CancellationToken.None);Validate();stream=c.Open(entry.Path,FileMode.Open,FileAccess.Read);return new Reader(stream,c,Validate);
        }catch{try{stream?.Dispose();}finally{c.Dispose();}throw;}
    }
    void ResetReaders(){for(int i=0;i<readers.Length;i++){var r=readers[i];readers[i]=null;try{r?.Dispose();}catch{}}}
    void Select(int index)
    {
        if(closed)throw new ObjectDisposedException(nameof(StreamingExport));ct.ThrowIfCancellationRequested();
        if(current==index)return;
        ResetReaders();if(state is {} old)finish(old);
        current=index;windowStart=-1;windowLength=0;policy=new AdaptivePolicy(readers.Length,adaptive);
        state=new TransferState(readers.Length){Total=entries[index].Size,Phase="Downloading"};start(state,index);
    }
    internal void ValidateEmpty(int index)
    {
        lock(gate){Select(index);readers[0]??=open(entries[index]);readers[0]!.Validate();if(readers[0]!.Stream.Length!=0)throw new IOException(I18n.T("來源檔案在傳輸時變動。"));}
    }
    internal int ReadAt(int index,long offset,IntPtr destination,int requested)
    {
        lock(gate){
            Select(index);var entry=entries[index];var st=state!;
            if(offset<0||requested<0)throw new ArgumentOutOfRangeException();
            if(offset>=entry.Size||requested==0)return 0;
            if(windowStart<0||offset<windowStart||offset-windowStart>=windowLength){
                long begin=offset/capacity*capacity;
                int length=(int)Math.Min(capacity,entry.Size-begin);
                buffer??=new byte[capacity];var bytes=buffer;
                windowStart=-1;windowLength=0;
                int count=(length-1)/segment+1;
                using var batch=CancellationTokenSource.CreateLinkedTokenSource(ct);
                int active=Math.Min(count,policy!.Limit);int next=-1;int failures=0;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                for(int i=active;i<readers.Length;i++){try{readers[i]?.Dispose();}catch{}readers[i]=null;st.Workers[i].Status="Waiting";}
                var tasks=Enumerable.Range(0,active).Select(i=>Task.Run(async ()=>{
                    var w=st.Workers[i];var token=batch.Token;
                    void Reset(){try{readers[i]?.Dispose();}catch{}readers[i]=null;}
                    try{
                        while(true){
                            token.ThrowIfCancellationRequested();int part=Interlocked.Increment(ref next);if(part>=count)break;
                            int local=part*segment,need=Math.Min(segment,length-local);
                            for(int attempt=1;;attempt++)try{
                                token.ThrowIfCancellationRequested();
                                if(readers[i]==null){w.Status="Connecting";await Task.Delay(150*i,token).ConfigureAwait(false);readers[i]=open(entry);}
                                var r=readers[i]!;r.Validate();int done=0;
                                w.Status="Downloading";r.Stream.Seek(begin+local,SeekOrigin.Begin);
                                while(done<need){token.ThrowIfCancellationRequested();int n=r.Stream.Read(bytes,local+done,Math.Min(256*1024,need-done));if(n<=0)throw new EndOfStreamException(I18n.T("遠端來源檔案提前結束。"));done+=n;Interlocked.Add(ref w.WireBytes,n);if(attempt>1)Interlocked.Add(ref st.RetryPayloadBytes,n);}
                                r.Validate();w.Status="Waiting";break;
                            }catch(Exception ex) when(attempt<TransferRecovery.Attempts&&!token.IsCancellationRequested&&TransferRecovery.Transient(ex)){
                                Reset();Interlocked.Increment(ref st.RetryAttempts);Interlocked.Increment(ref failures);w.Status=$"Retry {attempt}/{TransferRecovery.Attempts-1}";st.Events.Enqueue(TransferRecovery.RetryMessage(w.Id,begin/segment+part+1,attempt,ex));await Task.Delay(TransferRecovery.Delay(attempt),token).ConfigureAwait(false);
                            }
                        }
                    }catch{w.Status=token.IsCancellationRequested?"Cancelled":"Failed";batch.Cancel();throw;}
                })).ToArray();
                try{Task.WhenAll(tasks).GetAwaiter().GetResult();ct.ThrowIfCancellationRequested();windowStart=begin;windowLength=length;int old=policy.Limit;policy.Observe(length,watch.Elapsed.TotalSeconds,failures>0);TransferRecovery.ReportLimit(st,old,policy.Limit);}
                catch{ResetReaders();throw;}
            }
            int at=(int)(offset-windowStart),ncopy=Math.Min(requested,windowLength-at);
            Marshal.Copy(buffer!,at,destination,ncopy);
            // Position high-water is a progress estimate, not proof of destination commit.
            Interlocked.Exchange(ref st.Completed,Math.Max(Interlocked.Read(ref st.Completed),offset+ncopy));
            return ncopy;
        }
    }
    public void Dispose()
    {
        lock(gate){if(closed)return;closed=true;buffer=null;state=null;ResetReaders();}
    }
}

// PreserveSig is needed for S_FALSE at EOF. Native buffers avoid an unbounded
// managed byte[] allocation requested by a drag target. IID and vtable = IStream.
[ComVisible(true),Guid("0000000C-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellReadStream
{
    [PreserveSig] int Read(IntPtr pv,uint cb,IntPtr read);
    [PreserveSig] int Write(IntPtr pv,uint cb,IntPtr written);
    [PreserveSig] int Seek(long move,uint origin,IntPtr position);
    [PreserveSig] int SetSize(ulong size);
    [PreserveSig] int CopyTo(IntPtr target,ulong count,IntPtr read,IntPtr written);
    [PreserveSig] int Commit(uint flags);
    [PreserveSig] int Revert();
    [PreserveSig] int LockRegion(ulong offset,ulong count,uint type);
    [PreserveSig] int UnlockRegion(ulong offset,ulong count,uint type);
    [PreserveSig] int Stat(out STATSTG stat,uint flags);
    [PreserveSig] int Clone(out IntPtr stream);
}
[ComVisible(true),Guid("0C733A30-2A1C-11CE-ADE5-00AA0044773D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellSequentialStream
{
    [PreserveSig] int Read(IntPtr pv,uint cb,IntPtr read);
    [PreserveSig] int Write(IntPtr pv,uint cb,IntPtr written);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
internal sealed class ShellReadStream(StreamingExport session,int index,string name,long length,VirtualFileDrop lifetime,Action<string> report,long initial=0):IShellReadStream,IShellSequentialStream
{
    const int Invalid=unchecked((int)0x80070057), Denied=unchecked((int)0x80030005), ReadFault=unchecked((int)0x8003001E), NotImpl=unchecked((int)0x80004001);
    readonly object cursor=new();long position=initial;
    static void Put32(IntPtr p,uint n){if(p!=IntPtr.Zero)Marshal.WriteInt32(p,unchecked((int)n));}
    static void Put64(IntPtr p,ulong n){if(p!=IntPtr.Zero)Marshal.WriteInt64(p,unchecked((long)n));}
    int Fail(Exception e){report(e.Message);return ReadFault;}
    public int Read(IntPtr pv,uint cb,IntPtr read)
    {
        Put32(read,0);if(cb==0)return 0;if(pv==IntPtr.Zero||cb>int.MaxValue)return Invalid;
        lock(cursor){
            if(!lifetime.TryBeginStreamRead())return ReadFault;
            int done=0;
            try{
                while(done<(int)cb&&position<length){int n=session.ReadAt(index,position,IntPtr.Add(pv,done),(int)cb-done);if(n<=0)throw new EndOfStreamException();position+=n;done+=n;}
                return done==cb?0:1;
            }catch(Exception e){return Fail(e);}finally{Put32(read,(uint)done);lifetime.EndStreamRead();}
        }
    }
    public int Write(IntPtr pv,uint cb,IntPtr written){Put32(written,0);return Denied;}
    public int Seek(long move,uint origin,IntPtr result)
    {
        lock(cursor){try{long basis=origin switch{0=>0,1=>position,2=>length,_=>throw new ArgumentException()};long next=checked(basis+move);if(next<0)return Invalid;position=next;Put64(result,(ulong)next);return 0;}catch{return Invalid;}}
    }
    public int SetSize(ulong size)=>Denied;
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int NativeWrite(IntPtr self,IntPtr data,uint count,out uint written);
    public int CopyTo(IntPtr target,ulong count,IntPtr read,IntPtr written)
    {
        Put64(read,0);Put64(written,0);if(target==IntPtr.Zero)return Invalid;
        // COM IStream::Write is vtable slot 4 (IUnknown=0..2, Read=3).
        IntPtr data=IntPtr.Zero,actual=IntPtr.Zero;ulong totalRead=0,totalWritten=0;
        lock(cursor){if(!lifetime.TryBeginStreamRead())return ReadFault;try{
            var write=Marshal.GetDelegateForFunctionPointer<NativeWrite>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target),4*IntPtr.Size));
            data=Marshal.AllocHGlobal(65536);actual=Marshal.AllocHGlobal(4);
            while(totalRead<count){uint want=(uint)Math.Min(65536UL,count-totalRead);int hr=Read(data,want,actual);uint got=unchecked((uint)Marshal.ReadInt32(actual));totalRead+=got;if(hr<0)return hr;if(got==0)return 1;
                hr=write(target,data,got,out uint sent);totalWritten+=Math.Min(sent,got);if(hr<0)return hr;if(sent!=got)return unchecked((int)0x8003001D);if(got<want)return 1;}
            return 0;
        }catch(Exception e){return Fail(e);}finally{if(data!=IntPtr.Zero)Marshal.FreeHGlobal(data);if(actual!=IntPtr.Zero)Marshal.FreeHGlobal(actual);Put64(read,totalRead);Put64(written,totalWritten);lifetime.EndStreamRead();}}
    }
    public int Commit(uint flags)=>0;
    public int Revert()=>NotImpl;
    public int LockRegion(ulong offset,ulong count,uint type)=>NotImpl;
    public int UnlockRegion(ulong offset,ulong count,uint type)=>NotImpl;
    // STATFLAG_NONAME requires a null name despite the managed non-nullable annotation.
    public int Stat(out STATSTG stat,uint flags){stat=new STATSTG{pwcsName=(flags&1)!=0?null!:name,type=2,cbSize=length,grfMode=0};return 0;}
    public int Clone(out IntPtr stream){stream=IntPtr.Zero;lock(cursor){try{stream=Marshal.GetComInterfaceForObject(new ShellReadStream(session,index,name,length,lifetime,report,position),typeof(IShellReadStream));return 0;}catch(Exception e){return Fail(e);}}}
}
