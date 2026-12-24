using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Safe, read-only Linux disk wake reader using <c>posix_fadvise(POSIX_FADV_DONTNEED)</c>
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
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readSizeBytes);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Wake file not found at '{path}'. Create a 4 MiB random file first (e.g. dd if=/dev/urandom of={path} bs=4M count=1).",
                path);
        }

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
                $"Wake file '{path}' is empty. Populate it with non-zero bytes (e.g. 4 MiB from /dev/urandom).");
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
