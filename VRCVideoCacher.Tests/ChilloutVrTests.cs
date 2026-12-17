using System.Text;
using VRCVideoCacher.Utils;
using VRCVideoCacher.YTDL;
using Xunit;

namespace VRCVideoCacher.Tests;

// ChilloutVR reads the JSON its own yt-dlp arguments produce, so the cacher reruns those
// arguments on the URL it chose (the cache file, or the rule's final URL). Keeping the game's
// URL would resolve the wrong video; keeping its --js-runtimes would point our yt-dlp at the
// game's Deno, which on Linux is a Windows path inside the Proton prefix.
public class ChilloutVrArgumentTests
{
    private const string GameUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    [Fact]
    public void KeepsTheGamesOptionsAndDropsItsUrl()
    {
        var args = VideoId.BuildChilloutVrArgs(
            ["--dump-json", "--impersonate=Safari-15.3", "--extractor-arg", "youtube:player_client=web", GameUrl],
            GameUrl);

        Assert.Equal(["--dump-json", "--impersonate=Safari-15.3", "--extractor-arg", "youtube:player_client=web"], args);
    }

    [Fact]
    public void DropsTheGamesJsRuntimeInBothSpellings()
    {
        var args = VideoId.BuildChilloutVrArgs(
            ["-j", "--js-runtimes", @"deno:C:\Games\ChilloutVR\deno.exe", "--js-runtimes=deno:/x/deno", "--", GameUrl],
            GameUrl);

        Assert.Equal(["-j"], args);
    }

    [Fact]
    public void KeepsOptionValuesThatAreUrls()
    {
        // Only the game's video URL is replaced; another option's URL value stays with it.
        var args = VideoId.BuildChilloutVrArgs(["-j", "--referer", "https://example.com/", GameUrl], GameUrl);

        Assert.Equal(["-j", "--referer", "https://example.com/"], args);
    }

    [Fact]
    public void DescribesRatherThanDownloads_WhenNoArgumentsArrive()
    {
        // yt-dlp with only a URL downloads the video; the game is waiting for JSON.
        Assert.Equal(["--dump-json"], VideoId.BuildChilloutVrArgs([GameUrl], GameUrl));
    }
}

// Patching moves the game's yt-dlp to a backup. A stub left behind by an older build (after a
// crash) must not be mistaken for the game's yt-dlp, or the backup would hold a stub and the
// game would lose its real yt-dlp on restore.
public class YtdlpStubDetectionTests
{
    [Fact]
    public void RecognisesAnyStubBuildByItsMessage()
    {
        // String literals sit in a .NET binary as UTF-16.
        var olderStub = Encoding.Unicode.GetBytes("junk ERROR: [VRCVideoCacher] Connection refused. junk");
        Assert.True(YtdlpStub.IsStub(olderStub));
    }

    [Fact]
    public void DoesNotTakeTheGamesYtdlpForAStub()
    {
        var gameYtdlp = Encoding.ASCII.GetBytes("MZ yt-dlp python bundle VRCVideoCacher");
        Assert.False(YtdlpStub.IsStub(gameYtdlp));
    }
}
