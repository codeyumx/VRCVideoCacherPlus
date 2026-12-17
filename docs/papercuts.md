# Papercuts

Misses and recurring problems from past work, so they are not repeated. Add an entry when
something slips through: what happened, why, and how to avoid it next time. Newest first.

## Platform differences

### Test touched a class whose static constructor probes the machine (2026-12-17)
- **What:** `ProtonPathTests` passed on Windows but failed on the Linux CI runner and blocked
  the `2026.12.16-rc3` release. Calling `FileTools.MapProtonPath` ran `FileTools`' static
  constructor, which looks for Steam and VRChat folders and threw an IO error there.
- **Fix:** moved the logic to `Utils/ProtonPath.cs`, which has no static state.
- **Avoid:** keep testable logic out of classes with machine-probing static constructors, and
  remember CI runs on Linux.

### Windows-only test failure in `PyPyDanceTests` (known)
- `DeriveVideoId_RejectsUnsafeFileNames` with `..%5C..%5Cx.mp4` fails on Windows and passes on
  Linux CI. It predates `2026.12.16-rc3`. Not fixed yet.

### CRLF checkouts break shell scripts locally
- `scripts/release-notes.sh` fails under Git Bash on a CRLF checkout (`$'\r': command not
  found`). CI runs it on Linux and is fine. Run it on an LF checkout or skip it locally.

## Game integrations

### ChilloutVR stub patched the wrong file (2026-12-17)
- **What:** up to `2026.12.16-rc2`, Patch ChilloutVR wrote the stub to
  `ChilloutVR_Data/yt-dlp.exe`. ChilloutVR runs `youtube-dl.exe`, so the patch did nothing,
  and the server only handled ChilloutVR's JSON mode, not its download mode (`-P`).
- **Found by:** the strings in ChilloutVR's `Assembly-CSharp.dll` and its `Player.log`
  (`LocalLow/ChilloutVR/ChilloutVR/Player.log`).
- **Avoid:** verify the executable name and every call pattern from the game itself before
  shipping an integration. Marked "not yet tested in game" means exactly that.

### Checked-in stub binary went stale
- `VRCVideoCacher/yt-dlp-stub.exe` was last rebuilt months before the ChilloutVR stub code. Local
  builds embedded the old stub; only releases rebuild it. Rebuild it after changing
  `yt-dlp-stub/`.

## Tooling

### Git identity not configured on the dev machine
- Commits need `user.name`/`user.email`; the repository's commits use
  `codeyumx <codeyumx@users.noreply.github.com>`.
