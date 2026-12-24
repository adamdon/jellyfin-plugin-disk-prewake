using Jellyfin.Plugin.DiskPreWake.Configuration;
using Jellyfin.Plugin.DiskPreWake.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.DiskPreWake.Tests;

public sealed class DiskWakeCoordinatorTests
{
    private const int FourMiB = 4 * 1024 * 1024;

    private static (DiskWakeCoordinator Coordinator, IDiskWakeReader Reader, FakeTimeProvider Clock, PluginConfiguration Config) CreateSut(
        PluginConfiguration? config = null,
        Func<bool>? hasActivePlayback = null)
    {
        PluginConfiguration cfg = config ?? new PluginConfiguration();
        var reader = Substitute.For<IDiskWakeReader>();
        reader
            .WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<long>(call.ArgAt<int>(1)));

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 21, 0, 0, TimeSpan.Zero));
        var coordinator = new DiskWakeCoordinator(
            reader,
            () => cfg,
            hasActivePlayback ?? (() => false),
            clock,
            NullLogger<DiskWakeCoordinator>.Instance);

        return (coordinator, reader, clock, cfg);
    }

    [Fact]
    public async Task FirstConnectAfterStartup_WakesConfiguredPathAndUpdatesStatus()
    {
        var (sut, reader, clock, _) = CreateSut();
        using (sut)
        {
            WakeResult result = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "Living Room TV", "SessionControllerConnected"),
                CancellationToken.None);

            Assert.True(result.Executed);
            Assert.True(result.Success);
            Assert.Equal(FourMiB, result.TotalBytesRead);
            Assert.Equal(1, result.PathsWoken);
            Assert.Null(result.Error);

            await reader.Received(1).WakeAsync("/media/.prewake.bin", FourMiB, 4, Arg.Any<CancellationToken>());

            WakeStatusSnapshot status = sut.GetStatus();
            Assert.Equal(1, status.TotalWakeCount);
            Assert.Equal("Wholphin", status.LastWakeClient);
            Assert.Equal(clock.GetUtcNow(), status.LastWakeUtc);
            Assert.Equal(clock.GetUtcNow(), status.LastDiskActivityUtc);
            Assert.Null(status.LastError);
        }
    }

    [Theory]
    [InlineData("Wholphin", true)]
    [InlineData("wholphin", true)]
    [InlineData("  WHOLPHIN  ", true)]
    [InlineData("Jellyfin Web", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTargetClient_FiltersCaseInsensitively(string? client, bool expected)
    {
        var (sut, _, _, _) = CreateSut();
        using (sut)
        {
            Assert.Equal(expected, sut.IsTargetClient(client));
        }
    }

    [Fact]
    public void IsTargetClient_WildcardMatchesAnyClient()
    {
        var (sut, _, _, _) = CreateSut(new PluginConfiguration { TargetClients = ["*"] });
        using (sut)
        {
            Assert.True(sut.IsTargetClient("Jellyfin Web"));
            Assert.True(sut.IsTargetClient("Swiftfin"));
        }
    }

    [Fact]
    public async Task TryWakeAsync_SkipsWhenDisabledOrNonTargetClient()
    {
        var (sut, reader, _, config) = CreateSut();
        using (sut)
        {
            WakeResult wrongClient = await sut.TryWakeAsync(
                new WakeTrigger("Jellyfin Web", "Browser", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(wrongClient.Executed);

            config.Enabled = false;
            WakeResult disabled = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(disabled.Executed);
            Assert.Equal("Disabled", disabled.SkippedReason);

            await reader.DidNotReceiveWithAnyArgs().WakeAsync(default!, default, default, default);
        }
    }

    [Fact]
    public async Task IdleThreshold_SkipsUnderThresholdWithoutBumpingDiskActivityClock()
    {
        var (sut, reader, clock, _) = CreateSut(new PluginConfiguration { IdleThresholdMinutes = 90, CooldownSeconds = 10 });
        using (sut)
        {
            // Playback ends at t = 0
            sut.RecordDiskActivity();

            // User browses at t = 60m -> skipped, must NOT reset lastDiskActivityUtc to 60m
            clock.Advance(TimeSpan.FromMinutes(60));
            WakeResult skipped = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(skipped.Executed);

            // User opens again at t = 95m (35m after browse, 95m after playback) -> MUST wake!
            clock.Advance(TimeSpan.FromMinutes(35));
            WakeResult woken = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.True(woken.Executed);
            Assert.True(woken.Success);

            await reader.Received(1).WakeAsync("/media/.prewake.bin", FourMiB, 4, Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task Cooldown_EnforcedWhenIdleThresholdIsZero()
    {
        var (sut, reader, clock, _) = CreateSut(new PluginConfiguration { IdleThresholdMinutes = 0, CooldownSeconds = 120 });
        using (sut)
        {
            WakeResult first = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.True(first.Executed);

            clock.Advance(TimeSpan.FromSeconds(119));
            WakeResult second = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(second.Executed);

            clock.Advance(TimeSpan.FromSeconds(2));
            WakeResult third = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.True(third.Executed);

            await reader.Received(2).WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task ActivePlayback_SkipsWakeAndUpdatesLastDiskActivity()
    {
        bool playing = true;
        var (sut, reader, clock, _) = CreateSut(hasActivePlayback: () => playing);
        using (sut)
        {
            WakeResult duringPlay = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(duringPlay.Executed);
            Assert.Equal("Active playback in progress", duringPlay.SkippedReason);
            Assert.Equal(clock.GetUtcNow(), sut.GetStatus().LastDiskActivityUtc);

            // Playback stops; 10m later drives are still spinning so still skipped
            playing = false;
            clock.Advance(TimeSpan.FromMinutes(10));
            WakeResult shortlyAfter = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(shortlyAfter.Executed);

            await reader.DidNotReceiveWithAnyArgs().WakeAsync(default!, default, default, default);
        }
    }

    [Fact]
    public async Task ConcurrentRequests_SingleFlightExecutesReaderOnce()
    {
        var gate = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Substitute.For<IDiskWakeReader>();
        reader
            .WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => gate.Task);

        using var sut = new DiskWakeCoordinator(
            reader,
            () => new PluginConfiguration(),
            () => false,
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            NullLogger<DiskWakeCoordinator>.Instance);

        var trigger = new WakeTrigger("Wholphin", "TV", "SessionControllerConnected");
        Task<WakeResult>[] calls = Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => sut.TryWakeAsync(trigger, CancellationToken.None)))
            .ToArray();

        // Give concurrent tasks a moment to contend on the single-flight lock, then release the wake.
        await Task.Delay(50);
        gate.SetResult(FourMiB);

        WakeResult[] results = await Task.WhenAll(calls);
        Assert.Equal(1, results.Count(r => r.Executed));
        Assert.Equal(19, results.Count(r => !r.Executed));
        await reader.Received(1).WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReaderFailure_RecordsErrorAndRespectsCooldownWithoutAdvancingDiskActivity()
    {
        var (sut, reader, clock, _) = CreateSut(new PluginConfiguration { CooldownSeconds = 120 });
        reader
            .WakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<Task<long>>(_ => Task.FromException<long>(new FileNotFoundException("Missing wake file")));

        using (sut)
        {
            WakeResult failed = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);

            Assert.True(failed.Executed);
            Assert.False(failed.Success);
            Assert.Contains("Missing wake file", failed.Error, StringComparison.Ordinal);

            WakeStatusSnapshot status = sut.GetStatus();
            Assert.Equal(0, status.TotalWakeCount);
            Assert.Null(status.LastDiskActivityUtc);
            Assert.Contains("Missing wake file", status.LastError, StringComparison.Ordinal);

            // Immediate retry within cooldown is skipped so logs aren't spammed
            clock.Advance(TimeSpan.FromSeconds(30));
            WakeResult retry = await sut.TryWakeAsync(
                new WakeTrigger("Wholphin", "TV", "SessionControllerConnected"),
                CancellationToken.None);
            Assert.False(retry.Executed);
        }
    }

    [Fact]
    public async Task ForceWakeAsync_BypassesIdleAndCooldownAndWakesMultiplePaths()
    {
        var config = new PluginConfiguration
        {
            Enabled = false,
            WakePaths = ["/media/.prewake.bin", "/games/.prewake.bin", "/media/.prewake.bin"]
        };
        var (sut, reader, _, _) = CreateSut(config);
        using (sut)
        {
            sut.RecordDiskActivity();

            WakeResult manual = await sut.ForceWakeAsync(CancellationToken.None);
            Assert.True(manual.Executed);
            Assert.True(manual.Success);
            Assert.Equal(2, manual.PathsWoken);
            Assert.Equal(FourMiB * 2L, manual.TotalBytesRead);

            await reader.Received(1).WakeAsync("/media/.prewake.bin", FourMiB, 4, Arg.Any<CancellationToken>());
            await reader.Received(1).WakeAsync("/games/.prewake.bin", FourMiB, 4, Arg.Any<CancellationToken>());
        }
    }
}
