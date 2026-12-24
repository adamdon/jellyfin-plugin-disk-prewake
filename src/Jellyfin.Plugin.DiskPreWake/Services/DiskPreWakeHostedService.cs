using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Background hosted service that listens to Jellyfin's built-in <see cref="ISessionManager"/>
/// events and dispatches non-blocking disk pre-wake checks through a bounded single-slot channel.
/// </summary>
public sealed class DiskPreWakeHostedService : BackgroundService
{
    private readonly ISessionManager _sessionManager;
    private readonly DiskWakeCoordinator _coordinator;
    private readonly ILogger<DiskPreWakeHostedService> _logger;
    private readonly Channel<WakeTrigger> _wakeChannel;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskPreWakeHostedService"/> class.
    /// </summary>
    /// <param name="sessionManager">Jellyfin session manager.</param>
    /// <param name="coordinator">Disk wake coordinator.</param>
    /// <param name="logger">Logger instance.</param>
    public DiskPreWakeHostedService(
        ISessionManager sessionManager,
        DiskWakeCoordinator coordinator,
        ILogger<DiskPreWakeHostedService> logger)
    {
        _sessionManager = sessionManager;
        _coordinator = coordinator;
        _logger = logger;
        _wakeChannel = Channel.CreateBounded<WakeTrigger>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.SessionControllerConnected += OnSessionControllerConnected;
        _sessionManager.SessionStarted += OnSessionStarted;
        _sessionManager.SessionActivity += OnSessionActivity;
        _sessionManager.PlaybackStart += OnPlaybackEvent;
        _sessionManager.PlaybackProgress += OnPlaybackEvent;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;

        Log.ListeningForSessionEvents(_logger);
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.SessionControllerConnected -= OnSessionControllerConnected;
        _sessionManager.SessionStarted -= OnSessionStarted;
        _sessionManager.SessionActivity -= OnSessionActivity;
        _sessionManager.PlaybackStart -= OnPlaybackEvent;
        _sessionManager.PlaybackProgress -= OnPlaybackEvent;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;

        _wakeChannel.Writer.TryComplete();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background consumer loop must never terminate Jellyfin on transient wake errors.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (WakeTrigger trigger in _wakeChannel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    WakeResult result = await _coordinator.TryWakeAsync(trigger, stoppingToken).ConfigureAwait(false);
                    if (!result.Executed && result.SkippedReason is not null)
                    {
                        Log.SkippedWake(_logger, trigger.Client, trigger.Source, result.SkippedReason);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.UnexpectedTriggerError(_logger, ex, trigger.Client);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal server shutdown.
        }
    }

    private void OnSessionControllerConnected(object? sender, SessionEventArgs e) =>
        EnqueueIfTargetClient(e.SessionInfo, nameof(ISessionManager.SessionControllerConnected));

    private void OnSessionStarted(object? sender, SessionEventArgs e) =>
        EnqueueIfTargetClient(e.SessionInfo, nameof(ISessionManager.SessionStarted));

    private void OnSessionActivity(object? sender, SessionEventArgs e) =>
        EnqueueIfTargetClient(e.SessionInfo, nameof(ISessionManager.SessionActivity));

    private void OnPlaybackEvent(object? sender, PlaybackProgressEventArgs e) =>
        _coordinator.RecordDiskActivity();

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e) =>
        _coordinator.RecordDiskActivity();

    private void EnqueueIfTargetClient(SessionInfo? session, string source)
    {
        if (session is null || !_coordinator.IsTargetClient(session.Client))
        {
            return;
        }

        _wakeChannel.Writer.TryWrite(new WakeTrigger(session.Client, session.DeviceName, source));
    }
}
