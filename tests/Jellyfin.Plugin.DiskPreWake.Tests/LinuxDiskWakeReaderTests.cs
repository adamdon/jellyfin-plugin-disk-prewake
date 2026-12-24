using Jellyfin.Plugin.DiskPreWake.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.DiskPreWake.Tests;

public sealed class LinuxDiskWakeReaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"disk-prewake-tests-{Guid.NewGuid():N}");

    public LinuxDiskWakeReaderTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task WakeAsync_ReadsExact4MiBAcross4ParallelSlices()
    {
        const int fourMiB = 4 * 1024 * 1024;
        string path = Path.Combine(_tempDir, ".prewake.bin");
        byte[] payload = new byte[fourMiB];
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(path, payload);

        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);
        long bytesRead = await reader.WakeAsync(path, fourMiB, parallelReads: 4, CancellationToken.None);

        Assert.Equal(fourMiB, bytesRead);
    }

    [Fact]
    public async Task WakeAsync_CapsAtFileLengthWhenFileIsSmallerThanReadSize()
    {
        string path = Path.Combine(_tempDir, "small.bin");
        byte[] payload = new byte[64 * 1024];
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(path, payload);

        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);
        long bytesRead = await reader.WakeAsync(path, readSizeBytes: 4 * 1024 * 1024, parallelReads: 4, CancellationToken.None);

        Assert.Equal(payload.Length, bytesRead);
    }

    [Fact]
    public async Task WakeAsync_ThrowsFileNotFound_WhenMissing()
    {
        string path = Path.Combine(_tempDir, "does-not-exist.bin");
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            reader.WakeAsync(path, 1024, 4, CancellationToken.None));
    }

    [Fact]
    public async Task WakeAsync_ThrowsInvalidOperation_WhenEmptyFile()
    {
        string path = Path.Combine(_tempDir, "empty.bin");
        await File.WriteAllBytesAsync(path, []);
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.WakeAsync(path, 1024, 4, CancellationToken.None));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
