namespace MsSftp;

// Application payload counters, not TCP/IP or provider billing counters.
internal readonly record struct TrafficSnapshot(long Upload,long Download,long Verification,long Retries)
{
    internal static TrafficSnapshot From(TransferState state)
    {
        long bytes=state.Workers.Sum(w=>Math.Max(0,Interlocked.Read(ref w.WireBytes)));
        return new(state.Upload?bytes:0,state.Upload?0:bytes,Interlocked.Read(ref state.VerificationBytes),Interlocked.Read(ref state.RetryAttempts));
    }
}
