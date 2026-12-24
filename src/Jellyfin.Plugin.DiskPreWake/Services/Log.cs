using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiskPreWake.Services;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "DiskPreWake: Listening for Jellyfin client session events.")]
    public static partial void ListeningForSessionEvents(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "DiskPreWake: Skipped wake for client \"{Client}\" ({Source}): {Reason}")]
    public static partial void SkippedWake(ILogger logger, string client, string source, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DiskPreWake: Unexpected error processing wake trigger for client \"{Client}\".")]
    public static partial void UnexpectedTriggerError(ILogger logger, Exception exception, string client);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DiskPreWake: {Error}")]
    public static partial void ConfigurationWarning(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "DiskPreWake: Woke {PathCount} path(s) ({TotalBytes} bytes, {ParallelReads} parallel reads) for client \"{Client}\" via {Source} in {ElapsedMs} ms.")]
    public static partial void WakeSucceeded(ILogger logger, int pathCount, long totalBytes, int parallelReads, string client, string source, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DiskPreWake: Failed to wake storage for client \"{Client}\" via {Source} after {ElapsedMs} ms: {Error}")]
    public static partial void WakeFailed(ILogger logger, Exception exception, string client, string source, long elapsedMs, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "DiskPreWake: Auto-created {SizeBytes}-byte wake file at '{Path}'.")]
    public static partial void WakeFileAutoCreated(ILogger logger, long sizeBytes, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DiskPreWake: posix_fadvise(POSIX_FADV_DONTNEED) returned errno {ErrorCode} for '{Path}'.")]
    public static partial void PosixFadviseFailed(ILogger logger, int errorCode, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "DiskPreWake: libc posix_fadvise unavailable on this platform.")]
    public static partial void PosixFadviseUnavailable(ILogger logger, Exception exception);
}
