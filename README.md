<p align="center">
  <img src="docs/icon.png" alt="Disk Pre-Wake icon" width="128" height="128" />
</p>

<h1 align="center">Jellyfin Disk Pre-Wake</h1>

<p align="center">
  <a href="https://github.com/adamdon/jellyfin-plugin-disk-prewake/actions/workflows/ci.yml">
    <img src="https://github.com/adamdon/jellyfin-plugin-disk-prewake/actions/workflows/ci.yml/badge.svg" alt="CI" />
  </a>
  <a href="https://github.com/adamdon/jellyfin-plugin-disk-prewake/releases/latest">
    <img src="https://img.shields.io/github/v/release/adamdon/jellyfin-plugin-disk-prewake" alt="Latest Release" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/github/license/adamdon/jellyfin-plugin-disk-prewake" alt="License" />
  </a>
</p>

A lightweight, native Jellyfin 12 plugin that eliminates cold-start playback timeouts on sleeping NAS hard drives — **without** disabling HDD spin-down, adding polling loops, or running extra containers.

When Jellyfin's database and metadata live on an SSD while media lives on spinning HDDs with standby enabled, browsing is instant — until you press **Play** and your TV player times out waiting 10–25 seconds for a sleeping RAID array to spin up.

**Disk Pre-Wake** listens to Jellyfin's built-in `ISessionManager` events and silently performs an uncached parallel read across your HDD array the moment a configured client connects — so all drives spin up **while you browse**, and pressing Play starts immediately.

---

## Real-World Results

Measured on a 4× 8 TB Seagate IronWolf RAID 5 NAS (`mdadm` + `ext4`, 2-hour HDD standby, 16 GB RAM with 13 GB page cache):

| Metric | Before Disk Pre-Wake | With Disk Pre-Wake |
|---|---|---|
| **Cold start after >2h HDD sleep** | 19–32 s hang, player timeout (`stopped playback at 0ms`), manual back-and-forward retry | **~9.8 s silent parallel spin-up during browse → 1.0 s Direct Play on first try** |
| **Per-drive I/O during wake** | Serialized or stalled on first player read | **Exact 1.00 MiB read in parallel across all 4 drives, 0 writes** |
| **Overnight HDD sleep** | Unchanged | **Zero false wakes** (idle web tabs & background REST sync ignored) |

---

## Dashboard UI

<p align="center">
  <img src="docs/dashboard.png" alt="Disk Pre-Wake Jellyfin Dashboard configuration and live diagnostics" width="720" />
</p>

---

## How It Works

1. **100% Built-In Triggers (No Polling, No Middleware):** Subscribes to Jellyfin's `ISessionManager` (`SessionControllerConnected`, `SessionStarted`, `SessionActivity`, `PlaybackStart`, `PlaybackProgress`, `PlaybackStopped`) inside a standard `.NET` `BackgroundService`.
2. **Ignores Background Sync & Idle Browser Tabs:** Filters by Jellyfin client name (e.g., `Android TV`, `Wholphin`, `Swiftfin`, `Findroid`) and ignores routine REST reads so idle web tabs or Android TV Watch Next background syncs never wake your drives.
3. **Bypasses Linux RAM Cache & Wakes Full RAID Stripes in Parallel:** Calls `posix_fadvise(POSIX_FADV_DONTNEED)` before and after dispatching parallel `RandomAccess.Read` slices across a 4 MiB file — spinning up every drive in a multi-disk RAID stripe simultaneously at the hardware minimum latency, with zero ongoing writes and zero RAM cache pollution.
4. **Zero-SSH Setup:** Automatically creates the one-time 4 MiB random wake file on first run if your media mount is writable (and supports read-only `:ro` mounts with a manual `dd` file).
5. **Respects Your Sleep Policy:** Tracks real disk activity across all clients (pre-wakes + playback) and skips waking whenever drives are already spinning within your configured `IdleThresholdMinutes`.

---

## Installation

### 1. Add the Plugin Repository in Jellyfin

1. Open **Jellyfin Dashboard → Plugins → Repositories → `+`**
2. Name: `Disk Pre-Wake`
3. Repository URL:
   ```text
   https://raw.githubusercontent.com/adamdon/jellyfin-plugin-disk-prewake/gh-pages/manifest.json
   ```
4. Go to **Plugins → Catalog**, install **Disk Pre-Wake**, and **restart Jellyfin**.

### 2. Configure & Test

Open **Dashboard → Plugins → My Plugins → Disk Pre-Wake**:

| Setting | Default | Notes |
|---|---|---|
| **Enabled** | `true` | Master toggle for automatic pre-waking |
| **Target Clients** | `Android TV, Wholphin` | Comma-separated Jellyfin client names (case-insensitive). Use `*` for all clients. Check **Active Clients** in the diagnostics box to see exact names reported by your devices |
| **Wake File Paths** | `/media/.prewake.bin` | One container path per line, placed outside library subfolders so scans ignore it |
| **Auto-create wake file** | `true` | Atomically writes a random-byte wake file once if the parent folder exists and is writable. Never creates missing parent folders. Disable if your media mount is `:ro` |
| **Idle Threshold (minutes)** | `90` | Set slightly below your NAS HDD standby timer (e.g., `90` for a 2h standby). `0` = cooldown only |
| **Cooldown (seconds)** | `120` | Minimum seconds between wake attempts |
| **Read Size (MiB)** | `4` | Total bytes read per wake file (`>= 4 MiB` recommended for 4-disk RAID 5 so every stripe disk wakes) |
| **Parallel Reads** | `4` | Concurrent offset reads issued per wake file so RAID drives spin up together |
| **Wake Timeout (seconds)** | `35` | Outlasts Linux's 30 s SCSI per-disk timeout |

Click **Save**, then click **Test Wake Now** — on first run it creates `/media/.prewake.bin` automatically and reports the measured wake duration (`< 50 ms` when warm, `~9–15 s` when cold).

> **Read-only (`:ro`) media mounts:** Disable **Auto-create wake file** and create the file once on your NAS host:
> ```bash
> dd if=/dev/urandom of=/path/to/hdd/media/.prewake.bin bs=4M count=1
> ```

---

## Storage Compatibility & Caveats

- **Requirements:** Jellyfin `12.4+` (`.NET 10`) on Linux / Docker NAS.
- **Linux `ext4`, `xfs`, `btrfs`, `mdadm` RAID (TerraMaster, Synology, QNAP, Debian/Ubuntu):** Fully supported — Linux honors `posix_fadvise(POSIX_FADV_DONTNEED)` to bypass RAM page cache.
- **Unraid:** Supported — if your media spans separate spinning array disks, add one wake path per disk mount you want pre-woken.
- **ZFS (TrueNAS):** Note that ZFS uses its own ARC cache rather than the Linux page cache and does not evict cached blocks via `posix_fadvise`.
- **Why `Jellyfin Web` isn't enabled by default:** Idle browser tabs left open in the background frequently reconnect their WebSocket throughout the day and night; adding `Jellyfin Web` to **Target Clients** can prevent your drives from staying asleep.

---

## Local Development

```bash
# Build & run xUnit tests
dotnet test Jellyfin.Plugin.DiskPreWake.sln -c Release

# Release build (outputs src/Jellyfin.Plugin.DiskPreWake/bin/Release/net10.0/Jellyfin.Plugin.DiskPreWake.dll)
dotnet build src/Jellyfin.Plugin.DiskPreWake/Jellyfin.Plugin.DiskPreWake.csproj -c Release
```

### Releasing a New Version

Update `version` and `changelog` in `build.yaml` (and `<Version>` in `.csproj`), then tag and push (GitHub Actions runs all tests, packages the `.zip` via `jprm`, publishes a GitHub Release, and updates `manifest.json` on `gh-pages`):

```bash
git tag v1.2.0
git push origin v1.2.0
```

---

## License

MIT
