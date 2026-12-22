namespace MsSftp;

// Lazy indices + bounded retry queue: each chunk is owned by exactly one worker.
// No allocation proportional to the size of the file.
internal sealed class ChunkWork(long count,IReadOnlySet<long>? prior=null)
{
    readonly Queue<(long Index,int Attempt)> retries = new();
    long next, completed=prior?.Count??0;
    internal bool Done => completed == count;
    internal bool TryTake(out (long Index,int Attempt) item)
    {
        if(retries.TryDequeue(out item))return true;
        while(next<count&&prior?.Contains(next)==true)next++;
        if(next<count){item=(next++,1);return true;}
        item=default;return false;
    }
    internal void Complete()=>completed++;
    internal void Requeue((long Index,int Attempt) item)=>retries.Enqueue(item);
    internal void Retry((long Index,int Attempt) item)=>retries.Enqueue((item.Index,item.Attempt+1));
}
