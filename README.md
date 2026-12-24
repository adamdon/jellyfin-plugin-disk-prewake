# Jellyfin Disk Pre-Wake

A lightweight, native Jellyfin 12 plugin that eliminates cold-start playback timeouts on sleeping NAS hard drives.

When your Jellyfin server metadata/database runs on an SSD while your media lives on spinning HDDs with standby/spin-down enabled, browsing is instant — until you press **Play** and your TV player times out waiting 10–25 seconds for a sleeping RAID array to spin up.

**Disk Pre-Wake** listens to Jellyfin's built-in `ISessionManager` events and silently performs an uncached parallel read on your HDD array the moment a configured client connects — so all drives spin up **while you browse**, and pressing Play starts immediately.

---

## How It Works

1. **100% Built-In Triggers (No Polling, No Middleware):** Subscribes to Jellyfin's `ISessionManager` (`SessionControllerConnected`, `SessionStarted`, `SessionActivity`, `PlaybackStart`, `PlaybackProgress`, `PlaybackStopped`) inside a standard `.NET` `BackgroundService`.
2. **Ignores Background Sync & Other Clients:** Filters by Jellyfin client name (e.g., `Wholphin`) and ignores routine REST reads so idle web tabs or Android TV background channel syncs never accidentally wake your drives.
3. **Bypasses Linux RAM Cache & Wakes Full RAID Stripes in Parallel:** Uses `posix_fadvise(POSIX_FADV_DONTNEED)` before and after dispatching parallel `RandomAccess.Read` slices across a 4 MiB file — waking every drive in a multi-disk RAID 5/6 stripe simultaneously at the hardware minimum latency, with zero ongoing writes and zero RAM cache pollution.
4. **Zero-SSH Setup:** Automatically creates the one-time 4 MiB random wake file on first run if your media mount is writable (and supports read-only `:ro` mounts with a manual `dd` file).
5. **Respects Your Sleep Policy:** Tracks real disk activity across all clients (pre-wakes + playback) and skips waking whenever drives are already spinning within your configured `IdleThresholdMinutes`.

---

## Requirements

- **Jellyfin:** `12.4+` (`.NET 10`)
- **OS:** Linux / Docker NAS (read-write or read-only media mounts supported)

---

## Installation

### 1. Add the Plugin Repository in Jellyfin

1. Open **Jellyfin Dashboard → Plugins → Repositories → `+`**
2. Name: `Disk Pre-Wake`
3. Repository URL:
   ```text
   https://raw.githubusercontent.com/adamdon/jellyfin-plugin-disk-prewake/gh-pages/manifest.json
   ```
4. Go to **Plugins → Catalog**, install **Disk Pre-Wake**, and restart Jellyfin.

### 2. Configure & Test

Open **Dashboard → Plugins → Disk Pre-Wake**:

| Setting | Default | Notes |
|---|---|---|
| **Enabled** | `true` | Master toggle for automatic pre-waking |
| **Target Clients** | `Wholphin` | Comma-separated Jellyfin client names (case-insensitive). Use `*` for all clients. Check **Active Clients** in the diagnostics box to confirm exact names |
| **Wake File Paths** | `/media/.prewake.bin` | One container path per line, outside library subfolders so scans ignore it |
| **Auto-create wake file** | `true` | Automatically writes a random-byte wake file once if the parent folder exists and is writable. Disable if your media mount is `:ro` |
| **Idle Threshold (minutes)** | `90` | Set slightly below your NAS HDD sleep timer (e.g., `90` for a 2h standby). `0` = cooldown only |
| **Cooldown (seconds)** | `120` | Minimum seconds between wake attempts |
| **Read Size (MiB)** | `4` | Total bytes read per wake file (`>= 4 MiB` recommended for 4-disk RAID 5) |
| **Parallel Reads** | `4` | Concurrent offset reads so all RAID drives spin up together |
| **Wake Timeout (seconds)** | `35` | Outlasts Linux's 30s SCSI per-disk timeout |

Click **Save**, then click **Test Wake Now** — on first run it creates `/media/.prewake.bin` automatically and reports the measured wake duration (`< 50 ms` when warm, `~10–15 s` when cold).

> **Read-only (`:ro`) media mounts:** Disable **Auto-create wake file** and create the file once on your NAS host:
> ```bash
> dd if=/dev/urandom of=/path/to/hdd/media/.prewake.bin bs=4M count=1
> ```

---

## Local Development

```bash
# Build & run xUnit tests
dotnet test Jellyfin.Plugin.DiskPreWake.sln -c Release

# Release build (produces src/Jellyfin.Plugin.DiskPreWake/bin/Release/net10.0/Jellyfin.Plugin.DiskPreWake.dll)
dotnet build src/Jellyfin.Plugin.DiskPreWake/Jellyfin.Plugin.DiskPreWake.csproj -c Release
```

### Releasing a New Version

Update `version` and `changelog` in `build.yaml`, then tag and push (GitHub Actions runs all tests, packages the `.zip` via `jprm`, publishes a GitHub Release, and updates `manifest.json` on `gh-pages`):

```bash
git tag v1.1.0
git push origin v1.1.0
```

---

## License

MIT
