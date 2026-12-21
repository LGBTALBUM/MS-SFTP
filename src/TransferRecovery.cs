namespace MsSftp;

internal static class TransferRecovery
{
    internal const int Attempts = 5;
    // Local disk, permissions, changed source and host key failures are fatal.
    internal static bool Transient(Exception e) =>
        TransferFailure.Classify(e) is TransferFailureKind.Connection or TransferFailureKind.Timeout;
    // Only used for idempotent chunk reads/writes at a known offset and readback.
    // Whole requests and final renames are never replayed by this policy.
    internal static bool CanRetry(Exception e, int attempt, CancellationToken cancellation) =>
        !cancellation.IsCancellationRequested && attempt >= 1 && attempt < Attempts && Transient(e);
    internal static int Delay(int attempt) => Math.Min(8000, 500 * (1 << Math.Clamp(attempt - 1, 0, 4))) + Random.Shared.Next(0, 251);
    internal static string RetryMessage(int id, long chunk, int attempt, Exception e) =>
        I18n.F("TCP #{0:00} · 區塊 {1} · 重試 {2}/{3}：{4}", id, chunk, attempt, Attempts-1, e.Message);
    internal static void ReportLimit(TransferState state, int old, int next)
    {
        if(old!=next)state.Report(I18n.F("自適應連線：{0} → {1}",old,next), TransferEventKind.Adaptive);
    }
}
