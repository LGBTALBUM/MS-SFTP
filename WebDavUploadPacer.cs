using System.Diagnostics;

namespace MsSftp;

// Shared by uploads on one WebDAV connection. Zero disables pacing.
internal sealed class WebDavUploadPacer(int mebibytesPerSecond)
{
    readonly double bytesPerSecond = Math.Clamp(mebibytesPerSecond,0,1024) * 1048576d;
    readonly object gate = new();
    double next;
    internal async ValueTask WaitAsync(int bytes,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(bytesPerSecond==0 || bytes<=0)return;
        double delay;
        lock(gate){
            double now=Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
            next=Math.Max(next,now)+bytes/bytesPerSecond;
            delay=next-now;
        }
        await Task.Delay(TimeSpan.FromSeconds(delay),ct).ConfigureAwait(false);
    }
}
