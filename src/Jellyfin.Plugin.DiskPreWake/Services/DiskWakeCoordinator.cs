using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Jellyfin.Plugin.DiskPreWake.Configuration;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Coordinates idle-gap checks, cooldown enforcement, single-flight execution, and status telemetry
/// for Disk Pre-Wake.
/// </summary>
public sealed class DiskWakeCoordinator : IDisposable
{
    private const int BytesPerMegabyte = 1024 * 1024;

    private readonly IDiskWakeReader _reader;
    private readonly Func<PluginConfiguration> _configProvider;
    private readonly Func<bool> _hasActivePlayback;
    private readonly Func<IReadOnlyList<string>> _getActiveClients;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DiskWakeCoordinator> _logger;
    private readonly SemaphoreSlim _wakeLock = new(1, 1);
    private readonly Lock _stateLock = new();

    private DateTimeOffset? _lastDiskActivityUtc;
    private DateTimeOffset? _lastWakeAttemptUtc;
    private DateTimeOffset? _lastWakeSuccessUtc;
    private long? _lastWakeDurationMs;
    private string? _lastWakeClient;
    private long _totalWakeCount;
    private string? _lastError;
    private bool _wakeInProgress;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskWakeCoordinator"/> class for Jellyfin DI.
    /// </summary>
    /// <param name="reader">Uncached disk wake reader.</param>
    /// <param name="sessionManager">Jellyfin session manager.</param>
    /// <param name="timeProvider">Clock abstraction.</param>
    /// <param name="logger">Logger instance.</param>
    public DiskWakeCoordinator(
        IDiskWakeReader reader,
        ISessionManager sessionManager,
        TimeProvider timeProvider,
        ILogger<DiskWakeCoordinator> logger)
        : this(
            reader,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            () => sessionManager.Sessions.Any(static s => s.NowPlayingItem is not null),
            () => sessionManager.Sessions
                .Select(static s => s.Client)
                .Where(static c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            timeProvider,
            logger)
    {
    }

    internal DiskWakeCoordinator(
        IDiskWakeReader reader,
        Func<PluginConfiguration> configProvider,
        Func<bool> hasActivePlayback,
        TimeProvider timeProvider,
        ILogger<DiskWakeCoordinator> logger)
        : this(reader, configProvider, hasActivePlayback, static () => [], timeProvider, logger)
    {
    }

    internal DiskWakeCoordinator(
        IDiskWakeReader reader,
        Func<PluginConfiguration> configProvider,
        Func<bool> hasActivePlayback,
        Func<IReadOnlyList<string>> getActiveClients,
        TimeProvider timeProvider,
        ILogger<DiskWakeCoordinator> logger)
    {
        _reader = reader;
        _configProvider = configProvider;
        _hasActivePlayback = hasActivePlayback;
        _getActiveClients = getActiveClients;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Returns true if the given client name matches the configured <see cref="PluginConfiguration.TargetClients"/>.
    /// </summary>
    /// <param name="clientName">Client name from Jellyfin session info.</param>
    /// <returns><c>true</c> if the client should trigger pre-wake checks.</returns>
    public bool IsTargetClient(string? clientName)
    {
        if (string.IsNullOrWhiteSpace(clientName))
        {
            return false;
        }

        PluginConfiguration config = _configProvider();
        if (!config.Enabled || config.TargetClients is null || config.TargetClients.Length == 0)
        {
            return false;
        }

        string trimmedClient = clientName.Trim();
        foreach (string entry in config.TargetClients)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            string target = entry.Trim();
            if (target == "*" || string.Equals(target, trimmedClient, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Records real disk activity (such as media playback starting or stopping) so the idle-gap clock stays accurate.
    /// </summary>
    public void RecordDiskActivity()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            _lastDiskActivityUtc = now;
        }
    }

    /// <summary>
    /// Evaluates policy gates (enabled, client filter, active playback, idle gap, cooldown) and wakes
    /// configured disk paths when needed.
    /// </summary>
    /// <param name="trigger">Client session trigger metadata.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Outcome of the wake check or execution.</returns>
    public async Task<WakeResult> TryWakeAsync(WakeTrigger trigger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        PluginConfiguration config = _configProvider();

        if (!config.Enabled)
        {
            return Skipped("Disabled", now);
        }

        if (!IsTargetClient(trigger.Client))
        {
            return Skipped($"Client '{trigger.Client}' not in TargetClients", now);
        }

        if (_hasActivePlayback())
        {
            RecordDiskActivity();
            return Skipped("Active playback in progress", now);
        }

        int idleMinutes = Math.Clamp(config.IdleThresholdMinutes, 0, 1440);
        int cooldownSeconds = Math.Clamp(config.CooldownSeconds, 5, 86400);

        lock (_stateLock)
        {
            if (idleMinutes > 0
                && _lastDiskActivityUtc is DateTimeOffset lastActivity
                && (now - lastActivity) < TimeSpan.FromMinutes(idleMinutes))
            {
                return Skipped($"Disk active {(now - lastActivity).TotalMinutes:F0}m ago (< {idleMinutes}m threshold)", now);
            }

            if (_lastWakeAttemptUtc is DateTimeOffset lastAttempt
                && (now - lastAttempt) < TimeSpan.FromSeconds(cooldownSeconds))
            {
                return Skipped($"Within cooldown ({(now - lastAttempt).TotalSeconds:F0}s < {cooldownSeconds}s)", now);
            }
        }

        if (!await _wakeLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return Skipped("Wake already in progress", now);
        }

        try
        {
            return await ExecuteWakeCoreAsync(config, trigger.Client, trigger.Source, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _wakeLock.Release();
        }
    }

    /// <summary>
    /// Forces an immediate wake for manual verification from the Jellyfin Dashboard UI,
    /// bypassing client, idle-gap, and cooldown checks.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Outcome of the manual wake.</returns>
    public async Task<WakeResult> ForceWakeAsync(CancellationToken cancellationToken)
    {
        PluginConfiguration config = _configProvider();
        await _wakeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExecuteWakeCoreAsync(config, "Manual Test", "DashboardApi", cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _wakeLock.Release();
        }
    }

    /// <summary>
    /// Returns a thread-safe snapshot of current plugin telemetry.
    /// </summary>
    /// <returns>Status snapshot.</returns>
    public WakeStatusSnapshot GetStatus()
    {
        PluginConfiguration config = _configProvider();
        IReadOnlyList<string> activeClients = _getActiveClients();
        lock (_stateLock)
        {
            return new WakeStatusSnapshot(
                Enabled: config.Enabled,
                WakeInProgress: _wakeInProgress,
                LastWakeUtc: _lastWakeSuccessUtc,
                LastWakeDurationMs: _lastWakeDurationMs,
                LastWakeClient: _lastWakeClient,
                LastDiskActivityUtc: _lastDiskActivityUtc,
                TotalWakeCount: _totalWakeCount,
                LastError: _lastError,
                ActiveClients: activeClients);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _wakeLock.Dispose();
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Wake errors must be captured into plugin status and logged without crashing Jellyfin.")]
    private async Task<WakeResult> ExecuteWakeCoreAsync(
        PluginConfiguration config,
        string clientName,
        string source,
        CancellationToken cancellationToken)
    {
        string[] paths = (config.WakePaths ?? [])
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => p.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (paths.Length == 0)
        {
            DateTimeOffset emptyTime = _timeProvider.GetUtcNow();
            const string noPathsError = "No WakePaths configured.";
            lock (_stateLock)
            {
                _lastWakeAttemptUtc = emptyTime;
                _lastError = noPathsError;
            }

            Log.ConfigurationWarning(_logger, noPathsError);
            return new WakeResult(true, false, null, 0, 0, 0, noPathsError, emptyTime);
        }

        int readSizeMb = Math.Clamp(config.ReadSizeMegabytes, 1, 64);
        int readSizeBytes = readSizeMb * BytesPerMegabyte;
        int parallelReads = Math.Clamp(config.ParallelReads, 1, 16);
        int timeoutSeconds = Math.Clamp(config.WakeTimeoutSeconds, 5, 120);

        lock (_stateLock)
        {
            _wakeInProgress = true;
            _lastWakeAttemptUtc = _timeProvider.GetUtcNow();
        }

        long startTimestamp = _timeProvider.GetTimestamp();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            Task<long>[] wakeTasks = paths
                .Select(path => _reader.WakeAsync(path, readSizeBytes, parallelReads, config.AutoCreateWakeFile, timeoutCts.Token))
                .ToArray();

            long[] bytesReadPerPath = await Task.WhenAll(wakeTasks).ConfigureAwait(false);
            long totalBytes = bytesReadPerPath.Sum();
            long elapsedMs = (long)_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            DateTimeOffset completedUtc = _timeProvider.GetUtcNow();

            lock (_stateLock)
            {
                _wakeInProgress = false;
                _lastDiskActivityUtc = completedUtc;
                _lastWakeSuccessUtc = completedUtc;
                _lastWakeDurationMs = elapsedMs;
                _lastWakeClient = clientName;
                _totalWakeCount++;
                _lastError = null;
            }

            Log.WakeSucceeded(_logger, paths.Length, totalBytes, parallelReads, clientName, source, elapsedMs);

            return new WakeResult(true, true, null, elapsedMs, totalBytes, paths.Length, null, completedUtc);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_stateLock)
            {
                _wakeInProgress = false;
            }

            throw;
        }
        catch (Exception ex)
        {
            long elapsedMs = (long)_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            DateTimeOffset failedUtc = _timeProvider.GetUtcNow();
            string errorMessage = ex is OperationCanceledException
                ? $"Wake timed out after {timeoutSeconds}s."
                : ex.Message;

            lock (_stateLock)
            {
                _wakeInProgress = false;
                _lastError = errorMessage;
            }

            Log.WakeFailed(_logger, ex, clientName, source, elapsedMs, errorMessage);

            return new WakeResult(true, false, null, elapsedMs, 0, 0, errorMessage, failedUtc);
        }
    }

    private static WakeResult Skipped(string reason, DateTimeOffset timestampUtc) =>
        new(false, true, reason, 0, 0, 0, null, timestampUtc);
}
