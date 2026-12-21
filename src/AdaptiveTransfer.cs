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
