using System.Collections.Concurrent;

namespace MsSftp;

internal sealed class WorkerState(int id)
{
    public int Id { get; } = id;
    public long WireBytes;
    public string Endpoint="";
    public long InFlight;
    public volatile string Status = "Waiting";
}

internal enum TransferPhase
{
    Preparing, Uploading, Downloading, Validating, ServerVerification,
    ReadbackVerification, Packing, Unpacking, CheckingSource, Completed,
    SourceDeleted, Incomplete, MoveIncomplete
}

internal enum TransferEventKind
{
    PhaseChanged, Message, Retry, Verification, Resume, Adaptive, Cleanup
}

internal sealed record TransferPhaseInfo(TransferPhase Phase, string Label);
internal sealed record TransferEvent(long Sequence, DateTimeOffset Time,
    TransferEventKind Kind, TransferPhaseInfo Phase, string Message);

// Counters are sampled independently while workers run. A snapshot is suitable
// for progress display and diagnostics, not for deciding whether to commit files.
internal readonly record struct TransferProgressSnapshot(
    TransferPhaseInfo Phase, long Total, long Completed, long InFlight,
    long VerificationBytes, long RetryAttempts, long RetryPayloadBytes);

internal sealed class TransferState(int workers, bool upload = false)
{
    public WorkerState[] Workers { get; } = Enumerable.Range(1, workers).Select(i => new WorkerState(i)).ToArray();
    public bool Upload { get; } = upload;
    public long VerificationBytes;
    public long RetryAttempts;
    public long RetryPayloadBytes;
    public long Total;
    public long Completed;

    readonly object eventGate = new();
    readonly ConcurrentQueue<TransferEvent> events = new();
    TransferPhaseInfo phase = new(TransferPhase.Preparing, "Preparing");
    long sequence;
    int failure;
    internal TransferFailureKind Failure => (TransferFailureKind)Volatile.Read(ref failure);
    internal void RecordFailure(Exception error) =>
        Volatile.Write(ref failure, (int)TransferFailure.Classify(error));

    internal TransferPhaseInfo Phase => Volatile.Read(ref phase);

    internal void SetPhase(TransferPhase next, string? detail = null)
    {
        string label = next switch
        {
            TransferPhase.Preparing => "Preparing",
            TransferPhase.Uploading => "Uploading",
            TransferPhase.Downloading => "Downloading",
            TransferPhase.Validating => "Validating",
            TransferPhase.ServerVerification => "SHA-256 server verification",
            TransferPhase.ReadbackVerification => "SHA-256 verification (full remote read)",
            TransferPhase.Packing => "Packing files",
            TransferPhase.Unpacking => "Unpacking and verifying files",
            TransferPhase.CheckingSource => "Verified; checking source before deletion",
            TransferPhase.Completed => "Completed",
            TransferPhase.SourceDeleted => "Completed (source deleted)",
            TransferPhase.Incomplete => "Incomplete; temporary file may remain: " + detail,
            TransferPhase.MoveIncomplete => "Move incomplete; see log",
            _ => throw new ArgumentOutOfRangeException(nameof(next))
        };
        lock (eventGate)
        {
            if (phase.Phase == next && phase.Label == label) return;
            var updated = new TransferPhaseInfo(next, label);
            Volatile.Write(ref phase, updated);
            events.Enqueue(new(++sequence, DateTimeOffset.UtcNow, TransferEventKind.PhaseChanged, updated, label));
        }
    }

    internal void Report(string message, TransferEventKind kind = TransferEventKind.Message)
    {
        lock (eventGate)
            events.Enqueue(new(++sequence, DateTimeOffset.UtcNow, kind, phase, message));
    }

    internal bool TryReadEvent(out TransferEvent? item) => events.TryDequeue(out item);

    internal TransferProgressSnapshot Snapshot() => new(
        Phase, Interlocked.Read(ref Total), Interlocked.Read(ref Completed),
        Workers.Sum(w => Interlocked.Read(ref w.InFlight)),
        Interlocked.Read(ref VerificationBytes), Interlocked.Read(ref RetryAttempts),
        Interlocked.Read(ref RetryPayloadBytes));
}
