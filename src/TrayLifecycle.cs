namespace MsSftp;

internal enum TrayCloseAction { Hide, Wait, Exit }

// Pure policy used by the native UI and tested without creating a shell icon.
internal static class TrayLifecycle
{
    internal static bool CanFinishExit(bool requested,bool pending,bool blocked)=>requested&&!pending&&!blocked;
    internal static TrayCloseAction OnClose(CloseReason reason,bool requested,bool pending,bool blocked)
    {
        if(reason!=CloseReason.UserClosing)return TrayCloseAction.Exit;
        if(!requested)return blocked?TrayCloseAction.Wait:TrayCloseAction.Hide;
        return CanFinishExit(requested,pending,blocked)?TrayCloseAction.Exit:TrayCloseAction.Wait;
    }
}
