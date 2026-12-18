using System.Diagnostics;
using System.Net.Sockets;
using Renci.SshNet.Common;

namespace MsSftp;

// Pure policy: never treats low Mbps as a failure. Samples exclude idle time in
// the shell reader; the normal engine samples while unfinished chunks exist.
internal sealed class AdaptivePolicy(int maximum, bool enabled)
{
    readonly int max = Math.Max(1, maximum);
    internal int Limit { get; private set; } = enabled ? Math.Min(4, Math.Max(1, maximum)) : Math.Max(1, maximum);
    double elapsed, baseline, hold;
    long bytes;
    int previous;
    bool probing;
    internal void Observe(long transferred, double seconds, bool failed)
    {
        if (!enabled) return;
        if (failed)
        {
            if (hold <= 0 || probing) Limit = Math.Max(1, probing ? previous : Limit / 2);
            probing = false; baseline = 0; elapsed = 0; bytes = 0; hold = 20;
            return;
        }
        if (seconds <= 0) return;
        hold = Math.Max(0, hold - seconds);
        elapsed += seconds; bytes += Math.Max(0, transferred);
        if (elapsed < 5) return;
        double rate = bytes / elapsed; elapsed = 0; bytes = 0;
        if (probing)
        {
            if (rate < baseline * 1.05) { Limit = previous; hold = 30; }
            baseline = 0; probing = false; return;
        }
        if (hold > 0 || rate <= 0 || Limit >= max) return;
        previous = Limit; baseline = rate; probing = true;
        Limit = Math.Min(max, Limit + 2);
    }
}

internal static class TransferRecovery
{
    internal const int Attempts = 5;
    // Local disk, permissions, changed source and host key failures are fatal.
    internal static bool Transient(Exception e) => e is SshConnectionException or SshOperationTimeoutException or SocketException or TimeoutException;
    internal static int Delay(int attempt) => Math.Min(8000, 500 * (1 << Math.Clamp(attempt - 1, 0, 4))) + Random.Shared.Next(0, 251);
    internal static string RetryMessage(int id, long chunk, int attempt, Exception e) =>
        I18n.F("TCP #{0:00} · 區塊 {1} · 重試 {2}/{3}：{4}", id, chunk, attempt, Attempts-1, e.Message);
    internal static void ReportLimit(TransferState state, int old, int next)
    {
        if(old!=next)state.Events.Enqueue(I18n.F("自適應連線：{0} → {1}",old,next));
    }
}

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
    internal void Retry((long Index,int Attempt) item)=>retries.Enqueue((item.Index,item.Attempt+1));
}
