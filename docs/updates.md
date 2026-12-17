# Changelog

VRCVideoCacherPlus is codeyumx's fork of [EllyVR/VRCVideoCacher](https://github.com/EllyVR/VRCVideoCacher).
It caches the videos VRChat plays so they can be replayed from disk instead of re-downloaded.

Releases are bare version tags — `2026.8.14` — that match `<Version>` in
`VRCVideoCacher/VRCVideoCacher.csproj`, and each one attaches `VRCVideoCacherPlus.exe` (win-x64),
`VRCVideoCacherPlus` (linux-x64) and the browser extension (`VRCVideoCacherPlus-chrome-*.zip` to
load unpacked, and `VRCVideoCacherPlus-firefox-*.xpi`); a tag carrying a suffix, `2026.9.1-rc1`, is a
pre-release. A GitHub Actions workflow (`.github/workflows/release.yml`) publishes them: pushing
a tag builds both binaries and the extension packages and publishes the release. Newest release first; every entry
names the commits it came from so the history stays checkable.

Everything up to and including `2026.5.2` is upstream work the fork merged in, listed at the
bottom as tags only. The fork's own releases start at `2026.6.17`.

## Releasing

1. Move what matters out of `Unreleased` into a new section for the version being cut, with
   today's date: `## [2026.9.1] — 2026-09-01`.
2. Bump `<Version>` in `VRCVideoCacher/VRCVideoCacher.csproj` to match, commit, and push a tag
   with that name (`2026.9.1`, or `2026.9.1-rc1` for a pre-release).
3. Push the tag. The release workflow checks that this file has a section for it, builds both
   binaries, and publishes the release with that section as its notes — `scripts/release-notes.sh`
   is what reads the section, and it refuses a tag that has none.

---

## Unreleased

- **Sidebar order.** Active Connections now sits below Downloads, and Settings sits just above Logs.
- **Active Connections says it is VRChat-only.** When nothing is listed, the tab now explains it
  only covers VRChat. Its text (filter, Refresh, Sever All, the empty message) is now translated.
- **ChilloutVR's basics are tested in game:** caching, playing cached videos, and Now Playing.

## [2026.12.16-rc4] — 2026-12-17

Pre-release on top of `2026.12.16-rc3`.

- **ChilloutVR plays show under Now Playing.** With Patch ChilloutVR on, the app follows
  ChilloutVR's `Player.log` the way it follows VRChat's log: the video's title, progress, and
  whether it is loading, playing or failed. Leaving the world clears them.

## [2026.12.16-rc3] — 2026-12-17

Pre-release on top of `2026.12.16-rc2`.

- **Fixed: Patch ChilloutVR did nothing.** ChilloutVR runs `ChilloutVR_Data/youtube-dl.exe`, not
  `yt-dlp.exe`, so the stub was never called. The default location is now `youtube-dl.exe`. The
  stub older builds left at `ChilloutVR_Data/yt-dlp.exe` is removed on start; only a file that
  is the app's own stub is ever deleted.
- **ChilloutVR downloads go through the app.** Besides resolving with JSON, ChilloutVR downloads
  videos into its own `yt-dlp-cache` and plays the file. A cached video is now copied there, and
  any other video is downloaded with ChilloutVR's own options through the app's yt-dlp (cookies,
  Deno, FFmpeg) and then cached from that download instead of a second one.
- **ChilloutVR's yt-dlp stays patched** when the game downloads an update of it while the app runs.
- **Restoring without a backup** removes the stub, so the game downloads its own yt-dlp again.
- **Only ChilloutVR's known yt-dlp options are passed on**; others (such as `--exec`) are dropped
  and logged.
- **The stub waits up to 30 minutes** for the app, so a long download no longer times out.
- The startup log names VRCVideoCacherPlus.

## [2026.12.16] — 2026-12-16

Release on top of `2026.11.3`.

- **ChilloutVR support.** **Settings → Game Patching → Patch ChilloutVR** (off by default) routes
  ChilloutVR's video players through the app: cached videos play from disk and YouTube requests
  get your cookies. ChilloutVR reads yt-dlp's JSON rather than a bare URL, so the stub passes
  ChilloutVR's own yt-dlp arguments to the app, which runs them through its yt-dlp (with its
  cookies and Deno), or on the cached file's URL when the video is cached. A cached video's JSON
  carries the title, uploader and duration the app recorded and the file's own resolution and
  duration (read with the ffprobe that ships with FFmpeg). yt-dlp is found at
  `steamapps/common/ChilloutVR/ChilloutVR_Data/yt-dlp.exe` in the Steam library (also under
  Proton); **Browse...** points elsewhere. Not yet tested in game.
- **Use your own yt-dlp, Deno or FFmpeg.** **Settings → Download Settings → Utils → Use Custom
  Utils** shows a row per tool with **Browse...** and **Use Latest**: for example an older yt-dlp
  when the newest nightly has a bug. A picked file is checked first: it has to run, yt-dlp has
  to be 2025.11.12 or newer (the first with `--js-runtimes`) and Deno 2 or newer. Updates only
  ever replace the app's own copies, so **Use Latest** switches back at once. The Dashboard shows
  "Custom" for a picked tool.
- **Help icons.** Settings explanations (Utils, custom utils, the cache download pause and speed
  limit, pre-cached videos, ChilloutVR) and the Cookies page's beta-extension toggle now sit
  behind a **?** icon instead of hover text on the control or a grey line.
- **Fixed: a yt-dlp-stub left behind by an older build could replace the game's real yt-dlp in
  the backup.** Stubs are now recognised by content, not only by this build's hash, and replaced
  in place.
- **The stub logs next to itself** (`ytdl.log` in the game's yt-dlp folder) instead of always in
  VRChat's Tools folder.
- **Cookie uploads only from the known extensions.** The cookie endpoints accept the original
  Chrome Web Store extension, the Plus Chrome extension (now a fixed ID, set by a `key` in its
  manifest) and the first Firefox extension that uploads (`TrustedFirefoxExtensionOrigin`; clear
  it to pair a reinstalled one). Any other installed extension can no longer replace the cookie
  file. Reload the unpacked Plus Chrome extension after updating; its ID changes once.
- **Deno fallback download is verified.** When the GitHub API is unavailable, Deno now comes from
  its GitHub release download, checked against the release's `.sha256sum`.
- **PyPyDance video IDs are validated** before they become cache file names and yt-dlp output
  templates.

## [2026.11.3] — 2026-11-03

Release on top of `2026.9.30`. (`f4409c8`, `1cc7c93`, `055d96f`, `5298bc9`)

- **Cookies panel shows where cookies came from.** The status card now says which browser sent
  the current cookies and when (or that they were pasted manually), and a line lists the
  browsers the VRCVideoCacherPlus extension is connected from right now. The extension sends its
  browser name (`X-VRCVideoCacher-Browser`, e.g. "Brave 131", "Firefox 132"); uploads from the
  original extension are named from their User-Agent. The origin is kept in
  `youtube_cookies.source` next to the cookie jar, which is passed to yt-dlp unchanged.
- **Fixed: cookie validation and other app downloads failing with "access a socket in a way
  forbidden" (10013) under a VPN split tunnel.** .NET reached IPv4 hosts through dual-mode IPv6
  sockets, which Mullvad's split-tunnel driver refuses for excluded apps. Every HTTP client now
  connects with a socket per address family (`NetConnect`), so IPv6 hosts still work.
- **Install instructions for the extension** in the README and on every release page
  (`docs/release-install.md`, appended by the release workflow): unzip and drag the folder onto
  the extensions page in Chromium browsers, temporary or unsigned install in Firefox.
- **Fixed: refused YouTube URLs were sent to VRChat.** A prefetch that got HTTP 403 counted as a
  success, so AVPro was handed a URL googlevideo had already refused. A refused prefetch now
  triggers one fresh resolve, for Unity-player requests as well as AVPro.
- **Cookies that lose their login are reported and refreshed.** yt-dlp saves the cookie file back
  after each run; once YouTube expired the session, every later call quietly ran without
  cookies (and soon hit "Sign in to confirm you're not a bot"). The app now logs this once and
  asks the extension for fresh cookies.
- **YouTube metadata lookups no longer fail on format availability** (`--ignore-no-formats-error`),
  and a format error no longer triggers a pointless second lookup without cookies.
- **Logs keep 31 files instead of 5**, each capped at 10 MB and rolled over when full, rather than
  Serilog's default of going silent at 1 GB.
- **"Clear and set up again" on the Cookies page.** Deletes the current cookies (and their
  recorded source) and opens the cookie setup, starting at browser selection, to switch browser
  or YouTube account. The Dashboard's setup button opens the same flow.
- **Fixed: the sidebar didn't scroll.** With the update banner showing, or in a short window, the
  bottom tabs were cut off; the tab list now scrolls. The Cookies page buttons wrap instead of
  running off the panel.
- **Uploads from an unidentified Chromium browser read "Chrome/Chromium", not "Chrome".** Brave
  sends a plain Chrome User-Agent, so the old extension's uploads from Brave were labelled Chrome.
  The extension is now 1.1.0, so an outdated hand-installed copy is easy to spot.

## [2026.9.30-rc6] — 2026-10-16

`2026.9.30-rc5` with the Chrome extension as a `.zip`. (`fd0ca40`)

### Changed

- Releases attach the Chrome extension as a `.zip` to extract and load unpacked, instead of a
  `.crx`. Chromium browsers, Brave included, refuse a `.crx` from outside their store even
  when it is dragged in. The Firefox `.xpi` stays.

## [2026.9.30-rc5] — 2026-10-16

`2026.9.30-rc4` with the browser extension attached. (`078b261`)

### Changed

- Releases attach the browser extension again: the Chrome `.crx`, signed with the
  `CHROME_EXTENSION_PEM` secret, and the Firefox `.xpi`. A release fails instead of going out
  without them.

## [2026.9.30-rc4] — 2026-10-16

Cookie hardening on top of `2026.9.30-rc3`. (`8b9fd65`)

### Fixed

- **Cookies:** an upload or pasted cookie file is accepted only if it has an actual
  `LOGIN_INFO` row for `youtube.com`. Before, any text that contained both words passed. The
  cookie file is written atomically, so yt-dlp never reads half a file and two browsers
  can't interleave writes. On Linux/macOS it is owner-only (`0600`).
- **Beta extension:** after a failure it waits longer each time, from 5 s up to 60 s, instead
  of retrying every 5 s forever while the app is closed or the browser is logged out of
  YouTube. Reload the unpacked extension to pick this up.

### Removed

- The unused `GET /api/youtube-cookies/refresh-needed` endpoint. The beta extension uses
  `refresh-wait`.

## [2026.9.30-rc3] — 2026-10-16

Fixes on top of `2026.9.30-rc2`. (`fe32cc3`)

### Fixed

- **YouTube URLs:** channel live pages (`/@handle/live`) no longer become `watch?v=live` and fail
  with a 500. Shorts links with a trailing slash and `youtube-nocookie.com` embeds now resolve.
- **HLS:** manifests that differ only by a content query (`?id=a` vs `?id=b`) no longer share
  a cache file. The probe has a 10 s overall timeout, so a server that stalls mid-body can no
  longer hang `/getvideo`.
- **Rules:** Rewrite/Redirect rules now apply to start-up pre-cache, History and the manual queue,
  not only to in-game requests.
- A timed-out metadata lookup now kills its yt-dlp process instead of leaving it running. The
  no-cookies retry no longer passes the URL twice.
- Additional yt-dlp arguments keep escaped quotes (`\"`) inside quoted values.
- VRDancing metadata lookups no longer include the URL's query in the song code. A timeout in the
  third-party YouTube redirect check now falls back to the original URL.
- **Cache:** removing old files to stay under the size limit can no longer delete a file a
  download has just pinned and published.
- `PlusConfig.json` is renamed to `.bak` only after the migrated `Config.json` has been saved.
- SIGTERM on Linux goes through the normal shutdown every time. Before, the signal handler
  could be garbage-collected and then stop working.
- `--kill-existing-instance` no longer gives up when a process exits during the scan.
- **Severing:** the Now Playing button closes only the selected cached stream, not all of them.
  Only addresses that were actually severed stop being tracked. Linux `ss -K` failures are
  reported, and its filter now includes the local address. VRChat's process ID is looked up
  fresh before severing.
- **Log monitor:** a new VRChat log is read from the start, so its first lines are not missed.
  A slow address lookup can no longer bring back a session that was already cleared.
- **Bulk pre-cache:** temp files get their own unique names, so the downloader's start-up cleanup
  no longer deletes them. Manifest entries must be `<id>.mp4`/`.webm`, so a manifest can't
  overwrite other files in the cache folder.
- `#HttpOnly_` cookie rows are read, so `LOGIN_INFO` expiry and cookie validation now see them.
- The hosts entry counts as installed only if the whole managed block is present. A damaged
  block is repaired.
- Saving an unrelated setting no longer undoes unsaved edits to the "Block all Videos" rule.
- Releases build `yt-dlp-stub.exe` from source instead of shipping the checked-in copy.
  `publish.sh` points at `net10.0`. The build scripts stop at the first failed publish.
- The browser extension matches YouTube by hostname, so `notyoutube.com` no longer triggers a
  cookie upload.

## [2026.9.30] — 2026-09-30

Everything from [PR #1](https://github.com/codeyumx/VRCVideoCacherPlus/pull/1)
by [@Bluscream](https://github.com/Bluscream), curated down from its 138 commits, plus fixes on
top. Published as a pre-release first because of the size of the change.

### Added

- **Regex URI rules engine.** `Cache`, `Resolve`, `Redirect`, `Rewrite`, `Block` and `Direct`
  actions with capture-group substitution, a Rules tab with a live Test URL matcher, priority
  reordering, and defaults for Dropbox/Google Drive share links and several CDN bypasses.
- **Rules enforced wherever a URL enters**: the HTTP handler, History's Save-to-cache, the
  manual queue and the start-up pre-cache.
- **Site integrations** refactored into `Integrations/**` with a real base class, plus a fix
  for PyPyDance downloads all sharing one cache file.
- **Video Players toggle** that blocks in-game requests, with connection severing
  (`ss -t -K` and procfs on Linux, `SetTcpEntry` via Vanara on Windows, polkit/UAC elevation
  or a clear "needs root" message).
- **VRChat log monitor, Now Playing card and Active Connections grid.**
- Smaller UI: yt-dlp/Deno/FFmpeg tools card, transfer rate and time remaining in the download
  queue, Open File / Copy File Path in the cache browser, "Show" to open the settings folder.

### Changed

- Release assets are named `VRCVideoCacherPlus.exe` / `VRCVideoCacherPlus`; the updater, README
  links and extension packages follow. The SteamVR app key is now
  `com.github.codeyumx.vrcvideocacherplus`, and the PlusPlus fork's key is cleared as legacy.
- Builds up to 2026.8.14 kept the download rate limit, idle timeout and VP9 preference in
  `PlusConfig.json`. They are now read from it once into `Config.json`, and the file is renamed
  to `PlusConfig.json.bak`.

### Removed

- The `VRCVideoCacher.exe` / `VRCVideoCacher` release assets. Installs from 2026.8.14 or earlier
  look for those names and cannot self-update to this release; download it manually once.

### Fixed

- **Manual Download no longer freezes the UI when a playlist is queued.** Every queued video
  fired a queue-changed event and each event rebuilt the whole list with one SQLite title
  query per row — O(N²) queries for an N-video playlist. Titles are now looked up in one
  batched query, event bursts coalesce into a single refresh, and the enqueue loop yields
  every 25 items. The same commit fixed a yt-dlp pipe deadlock in `RunYtdlpAsync` and
  `GetPlaylistVideoInfos`, which read stdout to EOF before touching stderr. (`c0f054e`)
- Hardening: zip-slip and manifest validation, GitHub digest checks for downloaded tools,
  `yt-dlp` arguments passed via `ArgumentList` instead of a command line, CORS restricted to
  the origins that need it, link-local/SSRF rejection, atomic config writes, cache eviction
  fixes, database race fixes, and a schema reconciler for columns added by a new build.
- `POST /youtube-cookies` refuses requests from origins outside the allow-list instead of only
  withholding CORS headers; the SSRF guard also covers IPv4-mapped IPv6 addresses.
- yt-dlp progress, rate and ETA reach the download queue again (`--no-progress` is now limited
  to metadata calls), and a failed yt-dlp digest check keeps the existing binary instead of
  stopping start-up.
- A rule that forces an integration is no longer bypassed by redirect-walking, and
  `--kill-existing-instance` finds the renamed process.
- Restored the Stats and Error Popups translations the merge dropped.
- A `-rc` tag now builds a binary that reports the tag as its version, so release candidates
  update to the final release.

### Internal

- `BrowserExtension/chrome.pem` is ignored, so a signing key cannot be committed again; the
  extension is signed from the `CHROME_EXTENSION_PEM` repository secret. (`46a22b0`)

## [2026.8.14] — 2026-08-14

Fixes a startup crash introduced in 2026.8.13: when the cache held more than one format of the
same video, the Stats view threw while the main window was being constructed and the app never
opened. 2026.8.13 was removed rather than patched.

### Added

- Stats view: cache hit rate, bandwidth saved, most replayed videos. (`2e76075`)
- Pre-cache a list of video URLs at start-up, including multi-URL entries. (`37ed9aa`,
  `180d86e`)
- YouTube login cookie expiry shown in the Cookies panel. (`f6d51e1`)
- A test project covering cookie expiry parsing, cache stats maths and the BulkPreCache
  manifest loop. (`db94e14`, `01cd99d`)

### Fixed

- Startup crash when one video has several cached formats. (`dea17ad`)
- BulkPreCache aborted every remaining manifest when one URL failed. (`aee3dfa`)

### Documentation

- README: screenshots added, Features and FAQ collapsed, uninstall instructions moved out of
  the upstream FAQ section. (`d2bca58`, `d4549f9`, `0359e8a`, `102ca0f`)

## [2026.7.16] — 2026-07-16

Same commit as `2026.6.17`, re-tagged. (`c28b5f5`)

## [2026.6.17] — 2026-07-16

The fork's first release after the PlusPlus history restart. (`c28b5f5`)

### Added

- **Disable Error Popups** setting, wired through the log service and the settings view, with
  translations for all shipped locales. (`4316c6c`, `0d088c9`, `17661d5`, `73a9f6e`,
  `91bc82a`, `fe9d4ed`, `d00e923`, `d6202b9`, `973382b`, `8f08c38`, `8e34ba0`)
- Italian locale. (`eab9c5b`, `08ed8f2`)
- Beta extension cookie panel; the remote VVC config it used is gone. (`67639a6`)
- Selectable text in the Log Viewer, so errors can be copied. (`f7d9734`)
- Start-up check that every helper utility is present and working; Deno is validated by
  asking it `--version`. (`3c8cb4f`, `b555649`)
- In-flight YouTube/PyPyDance/VRDancing downloads are quarantined to their own temporary
  subdirectory while they download. (`4e3e34a`, `442ff2d`)

### Fixed

- Backend errors said nothing useful; they now name what failed. (`aa86a48`)
- Message of the day fetch. (`5386c6c`)
- AVPro requests fall back to 360p instead of failing. (`0b22213`)
- Patching failures log a warning rather than an error. (`04cd363`, `08ed8f2`)
- VVC config service error handling. (`d91e1b7`)
- VRDancing download logs aligned with the other two download paths. (`f34229f`)
- The admin warning was removed: Steam sometimes launches the app as admin, and the warning
  was noise. (`3fc4414`, `08ed8f2`)

### Changed

- Handle YouTube live URLs by playing them without caching. (`2efea00`)

### Internal

- `Initial commit (VRCVideoCacherPlus)` — the fork's history restarted here. (`ce78d78`)
- Version bumps and locale clean-up. (`b5128f0`, `2c3b164`, `96e0c82`, `6fa9e12`)

## Earlier releases

Merged in from upstream; these tags are the upstream project's releases, not this fork's.

| Tag | Date |
|---|---|
| `2026.7.2` | 2026-07-08 |
| `2026.7.1` | 2026-07-07 |
| `2026.5.2` | 2026-05-25 |
| `2026.4.3` | 2026-04-13 |
| `2026.4.2` | 2026-04-13 |
| `2026.4.1` | 2026-04-04 |
| `2026.3.17` | 2026-03-29 |
| `2026.3.16` | 2026-03-29 |
| `2026.3.15` | 2026-03-29 |
| `2026.3.14` | 2026-03-18 |
| `2026.3.13` | 2026-03-14 |
| `2026.3.12` | 2026-03-12 |
| `2026.3.11` | 2026-03-09 |
| `2026.3.10` | 2026-03-08 |
| `2026.3.9` | 2026-03-07 |
| `2026.3.8` | 2026-03-07 |
| `2026.3.7.1` | 2026-03-07 |
| `2026.3.7-1` | 2026-03-07 |
| `2026.3.7` | 2026-03-07 |
| `2026.1.9` | 2026-01-09 |
| `2026.1.4` | 2026-01-04 |
| `2026.04.01` | 2026-01-04 |
| `2025.11.24` | 2025-11-24 |
| `2025.11.8-ResoDev` | 2025-11-08 |
| `2025.11.5` | 2025-11-05 |
| `2025.10.3` | 2025-10-03 |
| `2025.9.29` | 2025-09-29 |
| `2025.8.6` | 2025-08-06 |
| `2025.7.16` | 2025-07-16 |
| `2025.7.14` | 2025-07-14 |
| `2025.5.18` | 2025-05-18 |
| `2025.5.14` | 2025-05-14 |
| `2025.5.12` | 2025-05-12 |
| `2025.5.9` | 2025-05-09 |
| `2025.5.7` | 2025-05-07 |
| `2025.4.21` | 2025-04-22 |
| `2025.1.8` | 2025-01-08 |
| `2024.12.9` | 2024-12-09 |
| `2024.11.27` | 2024-12-03 |

---

Published releases: <https://github.com/codeyumx/VRCVideoCacherPlus/releases> ·
Upstream: <https://github.com/EllyVR/VRCVideoCacher>
