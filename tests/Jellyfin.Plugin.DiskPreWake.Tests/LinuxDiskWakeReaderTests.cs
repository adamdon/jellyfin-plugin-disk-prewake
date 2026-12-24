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
        long bytesRead = await reader.WakeAsync(path, fourMiB, parallelReads: 4, autoCreate: false, CancellationToken.None);

        Assert.Equal(fourMiB, bytesRead);
    }

    [Fact]
    public async Task WakeAsync_AutoCreatesRandomFileWhenMissingAndParentExists()
    {
        const int oneMiB = 1024 * 1024;
        string path = Path.Combine(_tempDir, ".auto-prewake.bin");
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        long bytesRead = await reader.WakeAsync(path, oneMiB, parallelReads: 4, autoCreate: true, CancellationToken.None);

        Assert.Equal(oneMiB, bytesRead);
        Assert.True(File.Exists(path));
        Assert.Equal(oneMiB, new FileInfo(path).Length);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        byte[] sample = await File.ReadAllBytesAsync(path);
        Assert.Contains(sample, static b => b != 0);
    }

    [Fact]
    public async Task WakeAsync_AutoCreatesWhenExistingFileIsEmpty()
    {
        const int size = 64 * 1024;
        string path = Path.Combine(_tempDir, "empty-auto.bin");
        await File.WriteAllBytesAsync(path, []);
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        long bytesRead = await reader.WakeAsync(path, size, parallelReads: 4, autoCreate: true, CancellationToken.None);

        Assert.Equal(size, bytesRead);
        Assert.Equal(size, new FileInfo(path).Length);
    }

    [Fact]
    public async Task WakeAsync_NeverCreatesMissingParentDirectory()
    {
        string missingDirPath = Path.Combine(_tempDir, "nonexistent-mount", ".prewake.bin");
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            reader.WakeAsync(missingDirPath, 1024, 4, autoCreate: true, CancellationToken.None));

        Assert.False(Directory.Exists(Path.GetDirectoryName(missingDirPath)));
    }

    [Fact]
    public async Task WakeAsync_CapsAtFileLengthWhenFileIsSmallerThanReadSize()
    {
        string path = Path.Combine(_tempDir, "small.bin");
        byte[] payload = new byte[64 * 1024];
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(path, payload);

        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);
        long bytesRead = await reader.WakeAsync(path, readSizeBytes: 4 * 1024 * 1024, parallelReads: 4, autoCreate: false, CancellationToken.None);

        Assert.Equal(payload.Length, bytesRead);
    }

    [Fact]
    public async Task WakeAsync_ThrowsFileNotFound_WhenMissingAndAutoCreateDisabled()
    {
        string path = Path.Combine(_tempDir, "does-not-exist.bin");
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            reader.WakeAsync(path, 1024, 4, autoCreate: false, CancellationToken.None));
    }

    [Fact]
    public async Task WakeAsync_ThrowsInvalidOperation_WhenEmptyAndAutoCreateDisabled()
    {
        string path = Path.Combine(_tempDir, "empty.bin");
        await File.WriteAllBytesAsync(path, []);
        var reader = new LinuxDiskWakeReader(NullLogger<LinuxDiskWakeReader>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.WakeAsync(path, 1024, 4, autoCreate: false, CancellationToken.None));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
