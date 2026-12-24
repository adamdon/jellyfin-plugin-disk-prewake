using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Safe Linux disk wake reader using <c>posix_fadvise(POSIX_FADV_DONTNEED)</c>
/// plus parallel <see cref="RandomAccess"/> slices so multi-disk RAID stripes spin up concurrently.
/// </summary>
public sealed class LinuxDiskWakeReader : IDiskWakeReader
{
    // POSIX_FADV_DONTNEED == 4 on Linux x86_64, arm64, arm, and riscv64.
    private const int PosixFadvDontNeed = 4;

    private readonly ILogger<LinuxDiskWakeReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxDiskWakeReader"/> class.
    /// </summary>
    /// <param name="logger">Logger instance.</param>
    public LinuxDiskWakeReader(ILogger<LinuxDiskWakeReader> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<long> WakeAsync(
        string path,
        int readSizeBytes,
        int parallelReads,
        bool autoCreate,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readSizeBytes);

        EnsureWakeFileExists(path, readSizeBytes, autoCreate, cancellationToken);

        using SafeFileHandle handle = File.OpenHandle(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            FileOptions.RandomAccess);

        long fileLength = RandomAccess.GetLength(handle);
        if (fileLength <= 0)
        {
            throw new InvalidOperationException(
                $"Wake file '{path}' is empty. Populate it with non-zero bytes (e.g. dd if=/dev/urandom of={path} bs=4M count=1).");
        }

        int totalToRead = (int)Math.Min(readSizeBytes, fileLength);
        int sliceCount = Math.Clamp(parallelReads, 1, 16);
        if (totalToRead < sliceCount)
        {
            sliceCount = 1;
        }

        TryEvictPageCache(handle, path);

        try
        {
            int baseSliceSize = totalToRead / sliceCount;
            var tasks = new Task<long>[sliceCount];

            for (int i = 0; i < sliceCount; i++)
            {
                long offset = (long)i * baseSliceSize;
                int length = (i == sliceCount - 1) ? totalToRead - (int)offset : baseSliceSize;

                // Dispatch each slice via Task.Run so all pread() syscalls hit the kernel concurrently.
                tasks[i] = Task.Run(
                    () => ReadSlice(handle, offset, length, cancellationToken),
                    cancellationToken);
            }

            long[] counts = await Task.WhenAll(tasks).ConfigureAwait(false);

            long totalRead = 0;
            foreach (long count in counts)
            {
                totalRead += count;
            }

            return totalRead;
        }
        finally
        {
            TryEvictPageCache(handle, path);
        }
    }

    private void EnsureWakeFileExists(string path, int sizeBytes, bool autoCreate, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > 0)
        {
            return;
        }

        if (!autoCreate)
        {
            if (!info.Exists)
            {
                throw new FileNotFoundException(
                    $"Wake file not found at '{path}'. Enable AutoCreateWakeFile or create it manually (e.g. dd if=/dev/urandom of={path} bs=4M count=1).",
                    path);
            }

            throw new InvalidOperationException(
                $"Wake file '{path}' is empty. Enable AutoCreateWakeFile or populate it with non-zero bytes.");
        }

        string? parentDir = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
        {
            throw new DirectoryNotFoundException(
                $"Directory '{parentDir}' does not exist inside the Jellyfin container. Verify your volume mount and WakePaths setting.");
        }

        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            const int chunkSize = 256 * 1024;
            byte[] chunk = ArrayPool<byte>.Shared.Rent(chunkSize);
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunkSize))
                {
                    int remaining = sizeBytes;
                    while (remaining > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int toWrite = Math.Min(remaining, chunkSize);
                        Random.Shared.NextBytes(chunk.AsSpan(0, toWrite));
                        stream.Write(chunk, 0, toWrite);
                        remaining -= toWrite;
                    }

                    stream.Flush(flushToDisk: true);
                    TryEvictPageCache(stream.SafeFileHandle, tempPath);
                }

                File.Move(tempPath, path, overwrite: true);
                Log.WakeFileAutoCreated(_logger, sizeBytes, path);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            TryDeleteQuietly(tempPath);
            throw new IOException(
                $"Wake file '{path}' could not be auto-created (mount may be read-only): {ex.Message} Create it manually with: dd if=/dev/urandom of={path} bs=4M count=1",
                ex);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static long ReadSlice(SafeFileHandle handle, long offset, int length, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int bytesReadTotal = 0;
            while (bytesReadTotal < length)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead = RandomAccess.Read(
                    handle,
                    buffer.AsSpan(bytesReadTotal, length - bytesReadTotal),
                    offset + bytesReadTotal);

                if (bytesRead == 0)
                {
                    break;
                }

                bytesReadTotal += bytesRead;
            }

            return bytesReadTotal;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void TryEvictPageCache(SafeFileHandle handle, string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        bool addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            int fd = handle.DangerousGetHandle().ToInt32();
            int rc = PosixFadvise(fd, 0, 0, PosixFadvDontNeed);
            if (rc != 0)
            {
                Log.PosixFadviseFailed(_logger, rc, path);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.PosixFadviseUnavailable(_logger, ex);
        }
        finally
        {
            if (addedRef)
            {
                handle.DangerousRelease();
            }
        }
    }

    [DllImport("libc", EntryPoint = "posix_fadvise")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int PosixFadvise(int fd, long offset, long len, int advice);
}
