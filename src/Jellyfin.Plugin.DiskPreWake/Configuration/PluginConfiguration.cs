using System.Diagnostics.CodeAnalysis;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.DiskPreWake.Configuration;

/// <summary>
/// Persisted XML configuration for the Disk Pre-Wake plugin.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether automatic disk pre-waking is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the client names (case-insensitive) that trigger a pre-wake when connecting.
    /// Include <c>*</c> to match all clients.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "XML serialization in Jellyfin plugins requires mutable arrays to avoid list duplication on deserialization.")]
    public string[] TargetClients { get; set; } = ["Android TV", "Wholphin"];

    /// <summary>
    /// Gets or sets the file paths to read (read-only, uncached) in order to spin up sleeping drives.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "XML serialization in Jellyfin plugins requires mutable arrays to avoid list duplication on deserialization.")]
    public string[] WakePaths { get; set; } = ["/media/.prewake.bin"];

    /// <summary>
    /// Gets or sets a value indicating whether to automatically create missing wake files
    /// when their parent directory exists and is writable. Disable for strictly read-only media mounts.
    /// </summary>
    public bool AutoCreateWakeFile { get; set; } = true;

    /// <summary>
    /// Gets or sets the number of megabytes to read from each wake file (clamped 1..64 MiB).
    /// </summary>
    public int ReadSizeMegabytes { get; set; } = 4;

    /// <summary>
    /// Gets or sets the number of parallel offset reads issued per wake file (clamped 1..16)
    /// so multi-disk RAID stripes spin up concurrently instead of sequentially.
    /// </summary>
    public int ParallelReads { get; set; } = 4;

    /// <summary>
    /// Gets or sets the minimum idle minutes since last known disk activity before a client connect
    /// triggers a pre-wake (clamped 0..1440). Tune slightly below your NAS HDD standby timer.
    /// </summary>
    public int IdleThresholdMinutes { get; set; } = 90;

    /// <summary>
    /// Gets or sets the minimum seconds between wake attempts (clamped 5..86400).
    /// </summary>
    public int CooldownSeconds { get; set; } = 120;

    /// <summary>
    /// Gets or sets the timeout in seconds for a single wake attempt (clamped 5..120).
    /// </summary>
    public int WakeTimeoutSeconds { get; set; } = 35;
}
