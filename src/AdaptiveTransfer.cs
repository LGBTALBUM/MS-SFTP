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
    double elapsed, baseline, hold, failureHold;
    long bytes;
    int previous, ceiling=Math.Max(1, maximum);
    bool probing, settling;
    // Rejected probes lower the ceiling for this transfer to avoid repeated oscillation.
    int Ceiling => ceiling;
    internal void Rebaseline(){
        // A manual reset is not a network failure or a rejected probe.
        if(probing)Limit=previous;
        probing=false;settling=false;baseline=0;elapsed=0;bytes=0;hold=Math.Max(hold,10);
    }
    internal void Observe(long transferred, double seconds, bool failed)
    {
        if (!enabled) return;
        if(seconds>0){hold=Math.Max(0,hold-seconds);failureHold=Math.Max(0,failureHold-seconds);}
        if (failed)
        {
            // Concurrent failures often have the same underlying cause.
            // Avoid halving once for each worker in the same failure burst.
            if(probing||failureHold<=0){
                Limit=Math.Max(1,probing?previous:Limit/2);
                ceiling=Math.Min(ceiling,Limit);failureHold=30;
            }
            Rebaseline();hold=30;return;
        }
        if (seconds <= 0) return;
        elapsed+=seconds;bytes+=Math.Max(0,transferred);
        if(elapsed<10)return;
        double rate=bytes/elapsed;elapsed=0;bytes=0;
        if(probing){
            if(settling){settling=false;return;}
            if(rate<baseline*1.05){Limit=previous;ceiling=Math.Min(ceiling,previous);hold=30;}
            baseline=0;probing=false;return;
        }
        if(hold>0||rate<=0||Limit>=Ceiling)return;
        previous=Limit;baseline=rate;probing=true;settling=true;Limit=Math.Min(Ceiling,Limit+2);
    }
}
