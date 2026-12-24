namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Represents a client session event requesting a disk pre-wake check.
/// </summary>
/// <param name="Client">Jellyfin client name (e.g., <c>Wholphin</c>).</param>
/// <param name="DeviceName">Device display name, if available.</param>
/// <param name="Source">Event source name for logging (e.g., <c>SessionControllerConnected</c>).</param>
public sealed record WakeTrigger(string Client, string? DeviceName, string Source);

/// <summary>
/// Outcome of a disk pre-wake attempt.
/// </summary>
/// <param name="Executed">True if an actual disk read was attempted (not skipped by policy).</param>
/// <param name="Success">True if all configured wake paths were read without error.</param>
/// <param name="SkippedReason">Reason the wake was skipped, if <paramref name="Executed"/> is false.</param>
/// <param name="DurationMs">Measured wall-clock wake duration in milliseconds.</param>
/// <param name="TotalBytesRead">Total bytes read across all wake paths.</param>
/// <param name="PathsWoken">Number of wake paths successfully read.</param>
/// <param name="Error">Error message if the wake failed.</param>
/// <param name="TimestampUtc">UTC timestamp when the attempt completed.</param>
public sealed record WakeResult(
    bool Executed,
    bool Success,
    string? SkippedReason,
    long DurationMs,
    long TotalBytesRead,
    int PathsWoken,
    string? Error,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Point-in-time telemetry snapshot exposed to the Jellyfin Dashboard UI.
/// </summary>
/// <param name="Enabled">Whether automatic pre-wake is currently enabled.</param>
/// <param name="WakeInProgress">Whether a wake operation is currently running.</param>
/// <param name="LastWakeUtc">UTC timestamp of the last successful wake.</param>
/// <param name="LastWakeDurationMs">Measured duration in milliseconds of the last successful wake.</param>
/// <param name="LastWakeClient">Client name that triggered the last successful wake.</param>
/// <param name="LastDiskActivityUtc">UTC timestamp of the last recorded disk activity (wake or playback).</param>
/// <param name="TotalWakeCount">Total successful wakes since server startup.</param>
/// <param name="LastError">Most recent wake error message, if any.</param>
/// <param name="ActiveClients">Distinct client names currently seen in Jellyfin sessions.</param>
public sealed record WakeStatusSnapshot(
    bool Enabled,
    bool WakeInProgress,
    DateTimeOffset? LastWakeUtc,
    long? LastWakeDurationMs,
    string? LastWakeClient,
    DateTimeOffset? LastDiskActivityUtc,
    long TotalWakeCount,
    string? LastError,
    IReadOnlyList<string> ActiveClients);
