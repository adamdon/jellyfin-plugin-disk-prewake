namespace Jellyfin.Plugin.DiskPreWake.Services;

/// <summary>
/// Performs an uncached, read-only parallel read against a target file to spin up sleeping storage.
/// </summary>
public interface IDiskWakeReader
{
    /// <summary>
    /// Reads up to <paramref name="readSizeBytes"/> from <paramref name="path"/> across
    /// <paramref name="parallelReads"/> concurrent slices, bypassing or evicting OS page cache.
    /// </summary>
    /// <param name="path">Path to the wake file.</param>
    /// <param name="readSizeBytes">Total bytes to read.</param>
    /// <param name="parallelReads">Number of concurrent offset reads.</param>
    /// <param name="autoCreate">If true, creates a random-byte wake file when missing and parent directory is writable.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total bytes read.</returns>
    Task<long> WakeAsync(
        string path,
        int readSizeBytes,
        int parallelReads,
        bool autoCreate,
        CancellationToken cancellationToken);
}
