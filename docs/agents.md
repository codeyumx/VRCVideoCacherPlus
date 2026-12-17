# Notes for coding agents

Guidance for AI coding agents (and anyone else) working on this repository. Read
[papercuts.md](papercuts.md) too: it lists mistakes that have already happened here, so they
are not repeated.

## Build and test

- .NET 10 SDK. `dotnet test VRCVideoCacher.Tests` builds the app and runs the tests.
- CI runs the tests on **Linux** (`.github/workflows/release.yml`), while most development
  happens on Windows. A test that only passes on Windows fails the release.
- `yt-dlp-stub/` is built separately (`yt-dlp-stub/publish.bat`) and its exe is checked in at
  `VRCVideoCacher/yt-dlp-stub.exe` for local builds. Releases rebuild it from source, so a
  local build can embed a stale stub: rebuild it after changing `yt-dlp-stub/`.

## Releasing

See "Releasing" in [updates.md](updates.md). The tag must start with `<Version>` from
`VRCVideoCacher/VRCVideoCacher.csproj`, and `docs/updates.md` needs a section for it.

## Game integrations

- Before patching a game's yt-dlp, confirm which file the game actually runs, from its own
  binaries or logs, not from its name. ChilloutVR, for example, runs
  `ChilloutVR_Data/youtube-dl.exe`.
- Only delete files in a game folder that the app put there: check for the stub's marker with
  `YtdlpStub.IsStub` first. Games download their own tools into the same folders.
- Check every way a game calls yt-dlp (resolving vs. downloading) against its log before
  assuming the response format.

## Code

- Keep platform checks inside the code that needs them. Pure logic (path mapping, argument
  building) belongs in classes without static constructors that touch the file system, so it
  can be tested on any OS.
- Arguments from the local API are untrusted: any local program can call it.
