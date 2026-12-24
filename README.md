# Jellyfin Disk Pre-Wake

A lightweight, native Jellyfin 12 plugin that eliminates cold-start playback timeouts on sleeping NAS hard drives.

When your Jellyfin server metadata/database runs on an SSD while your media lives on spinning HDDs with standby/spin-down enabled, browsing is instant — until you press **Play** and your TV player times out waiting 10–25 seconds for a sleeping RAID array to spin up.

**Disk Pre-Wake** listens to Jellyfin's built-in `ISessionManager` events and silently performs a read-only, uncached parallel read on your HDD array the moment a configured client connects — so all drives spin up **while you browse**, and pressing Play starts immediately.

---

## How It Works

1. **100% Built-In Triggers (No Polling, No Middleware):** Subscribes to Jellyfin's `ISessionManager` (`SessionControllerConnected`, `SessionStarted`, `SessionActivity`, `PlaybackStart`, `PlaybackStopped`) inside a standard `.NET` `BackgroundService`.
2. **Ignores Background Sync & Other Clients:** Filters by Jellyfin client name (e.g., `Wholphin`) and ignores routine REST reads so idle web tabs or Android TV background channel syncs never accidentally wake your drives.
3. **Bypasses Linux RAM Cache & Wakes Full RAID Stripes in Parallel:** Uses `posix_fadvise(POSIX_FADV_DONTNEED)` before and after dispatching parallel `RandomAccess.Read` slices across a 4 MiB file — waking every drive in a multi-disk RAID 5/6 stripe simultaneously at the hardware minimum latency, with zero writes and zero RAM cache pollution.
4. **Respects Your Sleep Policy:** Tracks real disk activity across all clients (pre-wakes + playback) and skips waking whenever drives are already spinning within your configured `IdleThresholdMinutes`.

---

## Requirements

- **Jellyfin:** `12.4+` (`.NET 10`)
- **OS:** Linux / Docker NAS (read-only media mounts supported; works cleanly on non-Linux dev machines without `posix_fadvise`)
- A one-time 4 MiB wake file on each sleeping HDD volume

---

## Installation

### 1. Create a 4 MiB Wake File on Your Sleeping Volume (Once)

Place a 4 MiB random-byte file outside your library subfolders (so Jellyfin library scans ignore it):

```bash
dd if=/dev/urandom of=/path/to/hdd/media/.prewake.bin bs=4M count=1
```

*(Using `/dev/urandom` prevents sparse-file short-circuiting, and `bs=4M count=1` allocates a single contiguous extent spanning all drives in a 4-disk RAID 5 stripe.)*

### 2. Add the Plugin Repository in Jellyfin

1. Open **Jellyfin Dashboard → Plugins → Repositories → `+`**
2. Name: `Disk Pre-Wake`
3. Repository URL:
   ```text
   https://adamdon.github.io/jellyfin-plugin-disk-prewake/manifest.json
   ```
4. Go to **Plugins → Catalog**, install **Disk Pre-Wake**, and restart Jellyfin.

### 3. Configure & Test

Open **Dashboard → Plugins → Disk Pre-Wake**:

| Setting | Default | Notes |
|---|---|---|
| **Enabled** | `true` | Master toggle for automatic pre-waking |
| **Target Clients** | `Wholphin` | Comma-separated Jellyfin client names (case-insensitive). Use `*` for all clients |
| **Wake File Paths** | `/media/.prewake.bin` | One container path per line (supports multiple sleeping volumes) |
| **Idle Threshold (minutes)** | `90` | Set slightly below your NAS HDD sleep timer (e.g., `90` for a 2h standby). `0` = cooldown only |
| **Cooldown (seconds)** | `120` | Minimum seconds between wake attempts |
| **Read Size (MiB)** | `4` | Total bytes read per wake file (`>= 4 MiB` recommended for 4-disk RAID 5) |
| **Parallel Reads** | `4` | Concurrent offset reads so all RAID drives spin up together |
| **Wake Timeout (seconds)** | `35` | Outlasts Linux's 30s SCSI per-disk timeout |

Click **Save**, then click **Test Wake Now** to verify the file path and measure wake duration (`< 50 ms` when warm, `~10–15 s` when cold).

---

## Local Development

```bash
# Build & run xUnit tests
dotnet test Jellyfin.Plugin.DiskPreWake.sln -c Release

# Release build (produces src/Jellyfin.Plugin.DiskPreWake/bin/Release/net10.0/Jellyfin.Plugin.DiskPreWake.dll)
dotnet build src/Jellyfin.Plugin.DiskPreWake/Jellyfin.Plugin.DiskPreWake.csproj -c Release
```

### Local Docker Smoke Test

```bash
mkdir -p .local-jellyfin/{config/plugins/DiskPreWake,cache,media}
dd if=/dev/urandom of=.local-jellyfin/media/.prewake.bin bs=4M count=1
cp src/Jellyfin.Plugin.DiskPreWake/bin/Release/net10.0/Jellyfin.Plugin.DiskPreWake.dll \
   .local-jellyfin/config/plugins/DiskPreWake/

docker run --rm -p 8096:8096 \
  -v "$PWD/.local-jellyfin/config:/config" \
  -v "$PWD/.local-jellyfin/cache:/cache" \
  -v "$PWD/.local-jellyfin/media:/media:ro" \
  jellyfin/jellyfin:12.4
```

### Releasing a New Version

Tag and push (GitHub Actions runs all tests, packages the `.zip` via `jprm`, publishes a GitHub Release, and updates `manifest.json` on `gh-pages`):

```bash
git tag v1.0.0
git push origin v1.0.0
```

*(One-time GitHub repo setup: enable **Settings → Pages → Deploy from a branch → `gh-pages` / `(root)`** after the first release runs.)*

---

## License

MIT
