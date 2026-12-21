namespace MsSftp;

// Each slot is single-owner, gets a new item as soon as its previous item finishes.
internal static class SmallFileScheduler
{
    internal static async Task RunAsync(int count,int concurrency,CancellationToken cancellation,Func<int,int,CancellationToken,Task> run)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency);
        cancellation.ThrowIfCancellationRequested();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        int next=-1;
        var tasks=Enumerable.Range(0,Math.Min(count,concurrency)).Select(slot=>Task.Run(async ()=>{
            while(true){
                stop.Token.ThrowIfCancellationRequested();
                int item=Interlocked.Increment(ref next);
                if(item>=count)return;
                try{await run(slot,item,stop.Token).ConfigureAwait(false);}
                catch{stop.Cancel();throw;}
            }
        })).ToArray();
        var all=Task.WhenAll(tasks);
        try{await all.ConfigureAwait(false);}
        catch when(all.Exception!=null){
            throw all.Exception.Flatten().InnerExceptions.FirstOrDefault(x=>x is not OperationCanceledException)??all.Exception;
        }
    }
}
