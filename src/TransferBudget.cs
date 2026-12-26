using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MsSftp;

// Process-wide conservative reservations, including all concurrent file jobs.
// Not an OS quota. Reservations intentionally also count against other volumes.
internal static class TransferBudget
{
    internal sealed record Limits(long MinimumFreeBytes=2147483648L,long MaximumFileBytes=long.MaxValue,int MaximumDirectoryEntries=100000,long MaximumDragCacheBytes=53687091200L,int DragCacheTtlHours=24,int OleEndWaitSeconds=1800,int MaximumTransferHours=48,bool FtpPasvEx=false,string? DragCachePath=null,bool StreamingDragExport=false,int WebDavUploadLimitMiBps=0);
    static Limits limits=new();
    static string? dragCache;
    public static string DragCachePath=>dragCache??throw new InvalidOperationException();
    public static int DirectoryLimit=>limits.MaximumDirectoryEntries;
    public static TimeSpan CacheTtl=>TimeSpan.FromHours(limits.DragCacheTtlHours);
    public static TimeSpan OleEndWait=>TimeSpan.FromSeconds(limits.OleEndWaitSeconds);
    public static TimeSpan JobDeadline=>TimeSpan.FromHours(limits.MaximumTransferHours);
    public static bool FtpPasvEx=>limits.FtpPasvEx;
    public static int WebDavUploadLimitMiBps=>limits.WebDavUploadLimitMiBps;
    public static bool StreamingDragExport=>limits.StreamingDragExport;
    public static void CheckStreamingSelection(IEnumerable<long> sizes){foreach(long size in sizes)if(size<0||size>limits.MaximumFileBytes)throw new IOException(I18n.T("檔案大小超過傳輸預算或目的磁碟可用空間。"));}
    public static void Load(string dataDir)
    {
        dragCache=Path.Combine(dataDir,"drag-cache");
        string file=Path.Combine(dataDir,"transfer-limits.json");
        if(!File.Exists(file))return;
        var value=JsonSerializer.Deserialize<Limits>(File.ReadAllText(file),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
        if(value==null||value.WebDavUploadLimitMiBps is <0 or >1024||value.MinimumFreeBytes<0||value.MaximumFileBytes<=0||value.MaximumDragCacheBytes<=0||value.MaximumDirectoryEntries<1||value.MaximumDirectoryEntries>100000||value.DragCacheTtlHours is <1 or >8760||value.OleEndWaitSeconds is <15 or >86400||value.MaximumTransferHours is <1 or >720)
            throw new IOException(I18n.T("傳輸資源限制設定無效。"));
        limits=value;
        if(!string.IsNullOrWhiteSpace(value.DragCachePath)){
            string configured=Environment.ExpandEnvironmentVariables(value.DragCachePath);
            if(!Path.IsPathFullyQualified(configured)||configured.StartsWith(@"\\",StringComparison.Ordinal))
                throw new IOException(I18n.T("拖曳暫存路徑必須是本機磁碟的絕對資料夾路徑。"));
            configured=Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
            if(string.Equals(configured,Path.GetPathRoot(configured),StringComparison.OrdinalIgnoreCase)||new DriveInfo(Path.GetPathRoot(configured)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new IOException(I18n.T("拖曳暫存路徑必須是本機磁碟的絕對資料夾路徑。"));
            string relative=Path.GetRelativePath(configured,dataDir);
            if(!Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                throw new IOException(I18n.T("拖曳暫存路徑必須是本機磁碟的絕對資料夾路徑。"));
            dragCache=configured;
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="GetDiskFreeSpaceExW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool FreeSpace(string path,out ulong available,out ulong total,out ulong free);
    static long Available(string path)
    {
        string directory=Path.GetDirectoryName(SafeMove.RequireLocalDisk(path))??throw new IOException(I18n.T("無法確認目的磁碟空間。"));
        if(!FreeSpace(Path.EndsInDirectorySeparator(directory)?directory:directory+Path.DirectorySeparatorChar,out ulong available,out _,out _))
            throw new IOException(I18n.T("無法確認目的磁碟空間。"),new Win32Exception(Marshal.GetLastWin32Error()));
        return (long)Math.Min(available,(ulong)long.MaxValue);
    }
    static readonly object reservationGate=new();
    static long reserved,cacheReserved;
    internal static long ReservedBytes {get{lock(reservationGate)return reserved;}}
    internal sealed class Reservation : IDisposable
    {
        readonly string path;readonly bool cache;long held;bool disposed;
        internal Reservation(string path,long expected)
        {
            this.path=path;cache=IsDragCache(path);Grow(expected);
        }
        internal void Grow(long amount)
        {
            lock(reservationGate){
                ObjectDisposedException.ThrowIf(disposed,this);
                if(amount<0)throw new ArgumentOutOfRangeException(nameof(amount));
                if(amount==0)return;
                long free=Available(path);
                if(amount>Math.Max(0,free-limits.MinimumFreeBytes)-reserved ||
                    (cache&&amount>CacheRemaining()-cacheReserved))
                    throw new IOException(I18n.T("檔案大小超過傳輸預算或目的磁碟可用空間。"));
                reserved+=amount;held+=amount;if(cache)cacheReserved+=amount;
            }
        }
        public void Dispose()
        {
            lock(reservationGate){
                if(disposed)return;disposed=true;reserved-=held;if(cache)cacheReserved-=held;
            }
        }
    }
    internal static Reservation Reserve(string path,long expected)
    {
        lock(reservationGate){MaxForOutput(path,expected);return new Reservation(path,expected);}
    }
    internal static void CheckMaximum(long actual,long maximum)
    {
        if(actual<0||maximum<0||actual>maximum)throw new IOException(I18n.T("實際下載量超過傳輸預算。"));
    }
    public static long MaxForOutput(string path,long expected)
    {
        lock(reservationGate){
        long free=Available(path);
        long cap=Math.Min(limits.MaximumFileBytes,Math.Max(0,Math.Max(0,free-limits.MinimumFreeBytes)-reserved));
        if(IsDragCache(path)){long remaining=Math.Max(0,CacheRemaining()-cacheReserved);if(remaining<=0)throw new IOException(I18n.T("拖曳暫存容量不足；請釋放空間或調整暫存設定。"));cap=Math.Min(cap,remaining);}
        if(expected < -1 || expected>cap)throw new IOException(I18n.T("檔案大小超過傳輸預算或目的磁碟可用空間。"));
        if(free<limits.MinimumFreeBytes)throw new IOException(I18n.T("目的磁碟低於最低保留空間。"));
        return expected>=0?expected:cap;
        }
    }
    internal static bool IsDragCache(string path)
    {
        if(dragCache==null)return false;
        string relative=Path.GetRelativePath(dragCache,Path.GetFullPath(path));
        return !Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    static long CacheRemaining()=>Math.Max(0,limits.MaximumDragCacheBytes-CacheUsed());
    static long CacheUsed()
    {
        if(dragCache==null||!Directory.Exists(dragCache))return 0;
        DragCache.CheckAncestors(dragCache);
        var pending=new Stack<DirectoryInfo>();pending.Push(new DirectoryInfo(dragCache));long used=0;int count=0;
        while(pending.Count>0){var dir=pending.Pop();
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException(I18n.T("拖曳暫存目錄包含重解析點，已拒絕寫入。"));
            foreach(var item in dir.EnumerateFileSystemInfos()){
                if(++count>100000||(item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException(I18n.T("拖曳暫存目錄超出安全限制或包含重解析點。"));
                if(item is DirectoryInfo child)pending.Push(child);
                else if(item is FileInfo file){if(file.Length>long.MaxValue-used)return long.MaxValue;used+=file.Length;}
            }
        }
        return used;
    }
    internal record CacheStatus(long Used,long Limit,long Free,long Available);
    public static CacheStatus GetCacheStatus()
    {
        lock(reservationGate){
            long used=CacheUsed();long free=Available(Path.Combine(DragCachePath,".capacity-probe"));
            return new(used,limits.MaximumDragCacheBytes,free,Math.Min(Math.Max(0,Math.Max(0,limits.MaximumDragCacheBytes-used)-cacheReserved),Math.Max(0,Math.Max(0,free-limits.MinimumFreeBytes)-reserved)));
        }
    }
    // Snapshot, not an OS reservation. Unknown sizes remain guarded during transfer.
    public static void CheckExportSelection(IEnumerable<long> sizes,bool extraVerification)
    {
        var status=GetCacheStatus();long total=0,largest=0;
        foreach(long size in sizes){
            if(size<0)continue;
            if(size>limits.MaximumFileBytes||size>status.Available-total)
                throw new IOException(I18n.F("拖曳暫存容量不足；可用 {0} 位元組，無法容納所選檔案。",status.Available));
            total+=size;largest=Math.Max(largest,size);
        }
        if(status.Available<=0||(extraVerification&&largest>status.Available-total))
            throw new IOException(I18n.F("拖曳暫存容量不足；可用 {0} 位元組，無法容納所選檔案。",status.Available));
    }
    public static void CheckFloor(string path,long additional=0)
    {
        long free=Available(path);
        if(free<limits.MinimumFreeBytes||additional>free-limits.MinimumFreeBytes)
            throw new IOException(I18n.T("目的磁碟低於最低保留空間。"));
    }
    public static void ValidateLength(long expected,long actual)
    {if(expected>=0&&actual!=expected)throw new IOException(I18n.T("本機暫存檔大小不符。"));}
    public static List<T> BoundedList<T>(IEnumerable<T> entries)
    {
        var list=entries.Take(DirectoryLimit+1).ToList();
        if(list.Count>DirectoryLimit)throw new IOException(I18n.T("目錄項目數超過安全限制。"));
        return list;
    }
    public static int ReadWithIdleTimeout(Stream stream,Memory<byte> buffer,CancellationToken ct)
    {
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(60));
        try{return stream.ReadAsync(buffer,idle.Token).AsTask().GetAwaiter().GetResult();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException(I18n.T("網路讀取閒置逾時。"));}
    }
    public static void WriteWithIdleTimeout(Stream stream,ReadOnlyMemory<byte> buffer,CancellationToken ct)
    {
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(60));
        try{stream.WriteAsync(buffer,idle.Token).AsTask().GetAwaiter().GetResult();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException(I18n.T("網路寫入閒置逾時。"));}
    }
    // Used by all non-SFTP local downloads, including verification reads. The
    // limit is enforced before bytes reach the filesystem, not after a progress event.
    internal sealed class Output : Stream
    {
        readonly FileStream inner; readonly string path; readonly long cap,expected; readonly Reservation reservation; long nextCheck,held; bool completed,disposed,detached;
        public Output(string path,long expected,long maximum=long.MaxValue)
        {
            this.path=path;this.expected=expected;cap=Math.Min(MaxForOutput(path,expected),maximum);
            if(maximum<0||expected>cap)throw new IOException(I18n.T("實際下載量超過傳輸預算。"));
            held=Math.Max(0,expected);reservation=Reserve(path,held);
            try{inner=SafeMove.OpenResumeFile(path,true);}catch{reservation.Dispose();throw;}
        }
        void Check(int count)
        {
            if(count<0||Position>cap-count)throw new IOException(I18n.T("實際下載量超過傳輸預算。"));
            long end=Position+count;
            if(end>held){
                // Unknown length: reserve growth in bounded steps before writing.
                long growth=Math.Min(cap-held,Math.Max(end-held,8*1048576L));
                try{reservation.Grow(growth);held+=growth;}
                catch(IOException) when(growth>end-held){reservation.Grow(end-held);held=end;}
            }
            if(end>nextCheck){CheckFloor(path,count);nextCheck=Position+8*1048576L;}
        }
        public void Complete(){inner.Flush(true);ValidateLength(expected,Length);CheckFloor(path);completed=true;}
        internal FileStream DetachCompleted(){if(!completed||disposed||detached)throw new InvalidOperationException("Output is not available");detached=true;return inner;}
        public override void Write(byte[] buffer,int offset,int count){Check(count);inner.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer){Check(buffer.Length);inner.Write(buffer);}
        public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken ct){Check(count);return inner.WriteAsync(buffer,offset,count,ct);}
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default){Check(buffer.Length);return inner.WriteAsync(buffer,ct);}
        public override bool CanRead=>false;public override bool CanWrite=>true;public override bool CanSeek=>true;
        public override long Length=>inner.Length;
        public override long Position {get=>inner.Position;set{if(value<0||value>inner.Length)throw new IOException(I18n.T("實際下載量超過傳輸預算。"));inner.Position=value;}}
        public override long Seek(long offset,SeekOrigin origin){long old=Position;long value=inner.Seek(offset,origin);if(value<0||value>Length){inner.Position=old;throw new IOException(I18n.T("實際下載量超過傳輸預算。"));}return value;}
        public override void SetLength(long value){if(value<0||value>Length)throw new IOException(I18n.T("實際下載量超過傳輸預算。"));inner.SetLength(value);}
        public override int Read(byte[] b,int o,int n)=>throw new NotSupportedException();
        public override void Flush()=>inner.Flush();
        public override Task FlushAsync(CancellationToken ct)=>inner.FlushAsync(ct);
        protected override void Dispose(bool disposing){
            if(disposing&&!disposed){disposed=true;try{if(!completed){try{SafeMove.DeleteSource(inner,CancellationToken.None);}catch{inner.Dispose();}}else if(!detached)inner.Dispose();}finally{reservation.Dispose();}}
            base.Dispose(disposing);
        }
    }
}
