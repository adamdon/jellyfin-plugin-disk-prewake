using Jellyfin.Plugin.DiskPreWake.Configuration;
using Jellyfin.Plugin.DiskPreWake.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.DiskPreWake.Tests;

public sealed class DiskPreWakeHostedServiceTests
{
    [Fact]
    public async Task SessionControllerConnected_TriggersWakeForWholphinAndIgnoresWeb()
    {
        var wakeCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Substitute.For<IDiskWakeReader>();
        reader
            .WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                wakeCompleted.TrySetResult();
                return Task.FromResult<long>(call.ArgAt<int>(1));
            });

        var sessionManager = Substitute.For<ISessionManager>();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 21, 0, 0, TimeSpan.Zero));
        using var coordinator = new DiskWakeCoordinator(
            reader,
            () => new PluginConfiguration(),
            () => false,
            clock,
            NullLogger<DiskWakeCoordinator>.Instance);

        using var service = new DiskPreWakeHostedService(
            sessionManager,
            coordinator,
            NullLogger<DiskPreWakeHostedService>.Instance);

        await service.StartAsync(CancellationToken.None);

        // Non-target client (e.g. phantom 172.20.0.1 WebSocket) must be ignored
        sessionManager.SessionControllerConnected += Raise.EventWith(
            sessionManager,
            new SessionEventArgs { SessionInfo = new SessionInfo(sessionManager, NullLogger.Instance) { Client = "Jellyfin Web" } });

        await Task.Delay(50);
        await reader.DidNotReceiveWithAnyArgs().WakeAsync(default!, default, default, default, default);

        // Wholphin connects -> triggers wake immediately
        sessionManager.SessionControllerConnected += Raise.EventWith(
            sessionManager,
            new SessionEventArgs { SessionInfo = new SessionInfo(sessionManager, NullLogger.Instance) { Client = "Wholphin", DeviceName = "Android TV" } });

        await wakeCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, coordinator.GetStatus().TotalWakeCount);
        Assert.Equal("Wholphin", coordinator.GetStatus().LastWakeClient);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PlaybackProgressAndStopped_UpdateLastDiskActivityAcrossAllClients()
    {
        var reader = Substitute.For<IDiskWakeReader>();
        var sessionManager = Substitute.For<ISessionManager>();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 21, 0, 0, TimeSpan.Zero));

        using var coordinator = new DiskWakeCoordinator(
            reader,
            () => new PluginConfiguration { IdleThresholdMinutes = 90 },
            () => false,
            clock,
            NullLogger<DiskWakeCoordinator>.Instance);

        using var service = new DiskPreWakeHostedService(
            sessionManager,
            coordinator,
            NullLogger<DiskPreWakeHostedService>.Instance);

        await service.StartAsync(CancellationToken.None);

        sessionManager.PlaybackProgress += Raise.EventWith(
            sessionManager,
            new PlaybackProgressEventArgs());

        Assert.Equal(clock.GetUtcNow(), coordinator.GetStatus().LastDiskActivityUtc);

        clock.Advance(TimeSpan.FromMinutes(15));
        sessionManager.PlaybackStopped += Raise.EventWith(
            sessionManager,
            new PlaybackStopEventArgs());

        Assert.Equal(clock.GetUtcNow(), coordinator.GetStatus().LastDiskActivityUtc);

        // Wholphin connects 30 minutes later -> drives are still spinning, should NOT wake
        clock.Advance(TimeSpan.FromMinutes(30));
        sessionManager.SessionControllerConnected += Raise.EventWith(
            sessionManager,
            new SessionEventArgs { SessionInfo = new SessionInfo(sessionManager, NullLogger.Instance) { Client = "Wholphin" } });

        await Task.Delay(100);
        await reader.DidNotReceiveWithAnyArgs().WakeAsync(default!, default, default, default, default);

        await service.StopAsync(CancellationToken.None);
    }
}
