using VRCVideoCacher.YTDL;
using Xunit;

namespace VRCVideoCacher.Tests;

// A user-picked yt-dlp, Deno or FFmpeg replaces the one every video request runs, so a binary
// that is not that tool, or one too old for what the app relies on, must be refused at pick
// time rather than failing every request afterwards.
public class CustomToolTests
{
    [Theory]
    [InlineData("2025.11.12")]           // the oldest that accepts --js-runtimes
    [InlineData("2026.12.12")]
    [InlineData("2026.12.12.232920")]    // nightly builds add a time part
    public void Ytdlp_AcceptsSupportedVersions(string version) =>
        Assert.True(YtdlManager.IsSupportedYtdlpVersion(version));

    [Theory]
    [InlineData("2025.10.22")]           // predates --js-runtimes
    [InlineData("2023.03.04")]
    public void Ytdlp_RejectsVersionsTooOldForTheAppsArguments(string version) =>
        Assert.False(YtdlManager.IsSupportedYtdlpVersion(version));

    [Theory]
    [InlineData("ls (GNU coreutils) 9.5")] // any program that answers --version sorts above digits
    [InlineData("deno 2.8.0 (stable, release, x86_64-unknown-linux-gnu)")]
    public void Ytdlp_RejectsOtherPrograms(string versionLine) =>
        Assert.False(YtdlManager.IsSupportedYtdlpVersion(versionLine));

    [Theory]
    [InlineData("deno 2.0.0 (stable, release, x86_64-pc-windows-msvc)")]
    [InlineData("deno 2.9.9 (stable, release, x86_64-unknown-linux-gnu)")]
    [InlineData("deno 10.1.0")]           // a two-digit major is newer, not "1"
    public void Deno_AcceptsVersion2AndLater(string versionLine) =>
        Assert.True(YtdlManager.IsSupportedDenoVersion(versionLine));

    [Theory]
    [InlineData("deno 1.46.3 (stable, release, x86_64-unknown-linux-gnu)")] // yt-dlp's solver needs Deno 2
    [InlineData("2026.12.12")]                                              // yt-dlp picked by mistake
    public void Deno_RejectsOldVersionsAndOtherPrograms(string versionLine) =>
        Assert.False(YtdlManager.IsSupportedDenoVersion(versionLine));

    [Fact]
    public void Ffmpeg_AcceptsFfmpeg() =>
        Assert.True(YtdlManager.IsFfmpegVersion("ffmpeg version 7.1.1-full_build-www.gyan.dev Copyright (c) 2000-2025"));

    [Theory]
    [InlineData("ffprobe version 7.1.1 Copyright (c) 2007-2025")] // ships next to ffmpeg, easy to pick
    [InlineData("deno 2.9.9")]
    public void Ffmpeg_RejectsOtherPrograms(string versionLine) =>
        Assert.False(YtdlManager.IsFfmpegVersion(versionLine));

    [Fact]
    public async Task GetVersionLine_ReturnsNull_ForAFileThatDoesNotRun()
    {
        var path = Path.GetTempFileName();
        try
        {
            Assert.Null(await YtdlManager.GetVersionLine(path, "--version"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
