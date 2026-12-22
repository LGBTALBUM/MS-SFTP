namespace MsSftp;

// A UI operation owns its CTS. The scope merely associates a fresh, opaque
// identifier with each assignment; delayed WebView messages cannot cancel a
// different operation. All assignments and requests run on the UI thread.
internal sealed class CancellationScope
{
    internal CancellationTokenSource? Source { get; private set; }
    internal string? Id { get; private set; }
    internal void Set(CancellationTokenSource? source)
    {
        if(ReferenceEquals(Source,source))return;
        Source=source;Id=source==null?null:Guid.NewGuid().ToString("N");
    }
    internal bool TryCancel(string? id)
    {
        if(id==null||Id!=id||Source is not { IsCancellationRequested:false } source)return false;
        source.Cancel();return true;
    }
}
