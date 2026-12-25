using System.Net.Sockets;
using Renci.SshNet.Common;

namespace MsSftp;

internal enum TransferFailureKind
{
    None, Cancelled, HostKey, Authentication, AccessDenied, Timeout, Connection, Io, Unknown
}

internal static class TransferFailure
{
    // Classify only the exception at the operation boundary. An IOException may
    // represent a local disk failure or an uncertain remote write.
    internal static TransferFailureKind Classify(Exception error) => error switch
    {
        OperationCanceledException => TransferFailureKind.Cancelled,
        HostKeyException => TransferFailureKind.HostKey,
        SshAuthenticationException => TransferFailureKind.Authentication,
        UnauthorizedAccessException => TransferFailureKind.AccessDenied,
        SshOperationTimeoutException or TimeoutException => TransferFailureKind.Timeout,
        SocketException socket when socket.SocketErrorCode == SocketError.AccessDenied => TransferFailureKind.AccessDenied,
        SocketException socket when socket.SocketErrorCode == SocketError.TimedOut => TransferFailureKind.Timeout,
        // SSH.NET may leave the transport connected while its SFTP subsystem
        // has closed. Only this exact library error is a transient disconnect.
        InvalidOperationException invalid when invalid.Source=="Renci.SshNet" &&
            invalid.Message=="The session is not open." => TransferFailureKind.Connection,
        SshConnectionException or SocketException => TransferFailureKind.Connection,
        IOException => TransferFailureKind.Io,
        _ => TransferFailureKind.Unknown
    };
}

// Once a rename has been sent, a lost response cannot establish its outcome.
// Never retry the rename or delete its staging file automatically in that case.
internal sealed class CommitBoundary
{
    internal bool Started { get; private set; }
    internal bool Confirmed { get; private set; }
    internal bool Uncertain => Started && !Confirmed;

    internal void Begin(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Started) throw new InvalidOperationException("Commit already started.");
        Started = true;
    }

    internal void Confirm()
    {
        if (!Started || Confirmed) throw new InvalidOperationException("No pending commit.");
        Confirmed = true;
    }

    internal static void ReportUncertain(TransferState state, string destination, string temporary)
    {
        state.SetPhase(TransferPhase.Incomplete, temporary);
        state.Report(I18n.F("提交結果不明，請先檢查目的與暫存檔。目的：{0}；暫存：{1}",destination,temporary),
            TransferEventKind.Cleanup);
    }
}
