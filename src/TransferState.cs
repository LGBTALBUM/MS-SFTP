using System.Collections.Concurrent;

namespace MsSftp;

internal sealed class WorkerState(int id)
{
    public int Id { get; } = id;
    public long WireBytes;
    public string Endpoint="";
    internal volatile int ActivePath; // 0 idle; 1 primary; 2 auxiliary
    public long InFlight;
    public volatile string Status = "Waiting";
}

internal enum TransferPhase
{
    Preparing, Uploading, Downloading, Validating, LocalVerification, ServerVerification,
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
    internal volatile bool MultiPath;
    internal readonly long[] PathBytes=new long[2];
    internal bool AllowControls, AllowSkip;
    internal string ControlId { get; } = Guid.NewGuid().ToString("N");
    int resetGeneration;
    int skipVerification;
    long lastReset=long.MinValue;
    bool optionalVerification;
    internal bool VerificationSkipped { get; private set; }
    internal int ResetGeneration => Volatile.Read(ref resetGeneration);
    internal bool SkipRequested => Volatile.Read(ref skipVerification)!=0;
    bool ResetAvailable => AllowControls && phase.Phase is (TransferPhase.Uploading or TransferPhase.Downloading)
        && (lastReset==long.MinValue || System.Diagnostics.Stopwatch.GetElapsedTime(lastReset)>=TimeSpan.FromSeconds(3));
    internal bool CanReset { get { lock(eventGate) return ResetAvailable; } }
    internal bool CanSkip { get { lock(eventGate) return optionalVerification&&!SkipRequested; } }
    internal bool TryRequestReset(string id)
    {
        lock(eventGate){
            if(id!=ControlId||!ResetAvailable)return false;
            lastReset=System.Diagnostics.Stopwatch.GetTimestamp();
            Interlocked.Increment(ref resetGeneration);return true;
        }
    }
    internal bool TryRequestSkip(string id)
    {
        lock(eventGate){
            if(id!=ControlId||!optionalVerification||SkipRequested)return false;
            Interlocked.Exchange(ref skipVerification,1);return true;
        }
    }
    internal void BeginOptionalVerification(bool allowed)
    {
        lock(eventGate){optionalVerification=allowed&&AllowSkip&&phase.Phase is (TransferPhase.LocalVerification or TransferPhase.ServerVerification or TransferPhase.ReadbackVerification);}
    }
    internal void EndOptionalVerification(){lock(eventGate){optionalVerification=false;}}
    internal void MarkVerificationSkipped(){VerificationSkipped=true;}
    internal void DisableControls(){lock(eventGate){AllowControls=false;optionalVerification=false;}}
    public long VerificationBytes;
    internal long VerificationDone,VerificationTotal;
    internal void SetVerificationPhase(TransferPhase next,long bytes){
        Interlocked.Exchange(ref VerificationDone,0);Interlocked.Exchange(ref VerificationTotal,bytes);SetPhase(next);
    }
    internal bool Verifying => Phase.Phase is TransferPhase.LocalVerification or TransferPhase.ServerVerification or TransferPhase.ReadbackVerification;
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
            TransferPhase.LocalVerification => "SHA-256 local verification",
            TransferPhase.ServerVerification => "SHA-256 server verification",
            TransferPhase.ReadbackVerification => "SHA-256 verification (full remote read)",
            TransferPhase.Packing => "Packing files",
            TransferPhase.Unpacking => "Unpacking and verifying files",
            TransferPhase.CheckingSource => "Verified; checking source before deletion",
            TransferPhase.Completed => VerificationSkipped?"Completed (SHA-256 skipped)":"Completed",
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
