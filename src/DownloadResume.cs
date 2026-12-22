using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace MsSftp;

// Opt-in SFTP and validated direct HTTP downloads. No credentials on disk. One exclusive
// journal lease per destination/source identity, with a bounded set of completed chunk indices.
internal sealed class DownloadResume : IDisposable
{
    const int MaxChunks=1_000_000;
    const int Header=32;
    readonly FileStream journal;
    readonly FileStream data;
    readonly TransferBudget.Reservation? reservation;
    readonly HashSet<long> completed=new();
    readonly long count;
    internal string Temp { get; }
    internal string JournalPath { get; }
    internal FileStream Data=>data;
    internal bool Existing { get; }
    internal IReadOnlySet<long> Completed=>completed;
    static string Invalid=>I18n.T("續傳暫存無效或不完整；請檢查暫存檔後再重試。");
    internal static bool Supported(long count)=>count>=0&&count<=MaxChunks;
    internal static bool LocalSupported(string destination)
    {
        string full=Path.GetFullPath(destination),root=Path.GetPathRoot(full)??"";
        return root.Length==3&&root[1]==':'&&!full[3..].Contains(':')&&new DriveInfo(root).DriveType==DriveType.Fixed&&!TransferBudget.IsDragCache(full);
    }
    internal static byte[] Identity(ServerSettings s,string local,string remote,long size,DateTime time,long chunkSize)
        =>SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {v=1,host=s.Host.ToUpperInvariant(),s.Port,s.User,s.Fingerprint,local=Path.GetFullPath(local).ToUpperInvariant(),remote,size,ticks=time.Ticks,chunkSize}));
    internal DownloadResume(string destination,byte[] key,long size,long chunkSize)
    {
        if(size<0||chunkSize<=0||key.Length!=Header)throw new IOException(Invalid);
        count=size==0?0:(size-1)/chunkSize+1;
        if(!Supported(count)||!LocalSupported(destination))throw new IOException(Invalid);
        string parent=Path.GetDirectoryName(Path.GetFullPath(destination))!;
        DragCache.CheckAncestors(parent);
        string stem=Path.Combine(parent,".ms-sftp-resume-"+Convert.ToHexString(key).ToLowerInvariant());
        Temp=stem+".part";JournalPath=stem+".journal";
        Existing=File.Exists(JournalPath);
        // No open-or-create: never truncate an existing unknown object.
        if(!Existing)reservation=TransferBudget.Reserve(Temp,size);
        try{journal=SafeMove.OpenResumeFile(JournalPath,!Existing);}catch{reservation?.Dispose();throw;}
        FileStream? opened=null;
        try{
            if(Existing){
                if(journal.Length<Header||journal.Length>Header+count*8+7)throw new IOException(Invalid);
                Span<byte> header=stackalloc byte[Header];journal.ReadExactly(header);
                if(!header.SequenceEqual(key))throw new IOException(Invalid);
                opened=SafeMove.OpenResumeFile(Temp,false);
                if(opened.Length!=size)throw new IOException(Invalid);
                TransferBudget.CheckStreamingSelection([size]);TransferBudget.CheckFloor(Temp);
                Span<byte> record=stackalloc byte[8];
                while(journal.Length-journal.Position>=8){journal.ReadExactly(record);long index=BinaryPrimitives.ReadInt64LittleEndian(record);if(index<0||index>=count||!completed.Add(index))throw new IOException(Invalid);}
                // A crash can leave an incomplete trailing record. It is never a completed chunk.
                journal.SetLength(journal.Position);journal.Flush(true);
            }else{
                opened=SafeMove.OpenResumeFile(Temp,true);opened.SetLength(size);opened.Flush(true);TransferBudget.CheckFloor(Temp);
                journal.Write(key);journal.Flush(true);
            }
            data=opened!;
        }catch{
            // Clean up only objects created by this constructor and only by
            // their existing handles; never delete a pre-existing partial.
            if(!Existing){
                if(opened!=null){try{SafeMove.DeleteSource(opened,CancellationToken.None);}catch{opened.Dispose();}}
                try{SafeMove.DeleteSource(journal,CancellationToken.None);}catch{journal.Dispose();}
            }else{opened?.Dispose();journal.Dispose();}
            reservation?.Dispose();
            throw;
        }
    }
    // Caller serializes checkpoint operations with the scheduler lock. First
    // persist file data, then persist the index; a crash before either repeats work.
    internal void Record(long index)
    {
        if(index<0||index>=count||completed.Contains(index))throw new IOException(Invalid);
        RandomAccess.FlushToDisk(data.SafeFileHandle);
        Span<byte> record=stackalloc byte[8];BinaryPrimitives.WriteInt64LittleEndian(record,index);
        journal.Write(record);journal.Flush(true);completed.Add(index);
    }
    internal void Reset()
    {
        journal.SetLength(Header);journal.Position=Header;journal.Flush(true);completed.Clear();
    }
    internal void Finish(){try{SafeMove.DeleteSource(journal,CancellationToken.None);}catch(System.ComponentModel.Win32Exception){journal.Dispose();}}
    public void Dispose(){try{data.Dispose();journal.Dispose();}finally{reservation?.Dispose();}}
}
