namespace MsSftp;

// Only an unavailable digest operation is eligible for fallback. A digest
// mismatch, source mutation, host-key rejection, auth error or cancellation
// is never converted into a successful verification.
internal sealed class ServerDigestUnavailable(string reason, Exception? inner=null)
    : IOException(I18n.F("伺服器端 SHA-256 失敗：{0}",reason),inner) { }

internal enum VerificationDecision { Stop, RetryServer, Readback }

internal static class VerificationPolicy
{
    internal static byte[]? AttemptServer(ref bool enabled,bool auto,Func<byte[]> operation,
        TransferState state,CancellationToken ct,Func<ServerDigestUnavailable,bool,VerificationDecision>? choose=null)
    {
        if(!enabled)return null;
        bool retried=false;
        while(true){
            ct.ThrowIfCancellationRequested();
            try { return operation(); }
            catch(ServerDigestUnavailable ex){
                ct.ThrowIfCancellationRequested();
                state.Report(ex.Message,TransferEventKind.Verification);
                var decision=auto?VerificationDecision.Readback:choose?.Invoke(ex,!retried)??VerificationDecision.Stop;
                ct.ThrowIfCancellationRequested();
                if(decision==VerificationDecision.RetryServer&&!retried){
                    retried=true;state.Report(I18n.T("重新執行伺服器端 SHA-256。"),TransferEventKind.Verification);continue;
                }
                if(decision!=VerificationDecision.Readback)throw;
                enabled=false;
                state.Report(I18n.T("已切換完整回讀；保留已傳輸資料。"),TransferEventKind.Verification);
                return null;
            }
        }
    }
}
