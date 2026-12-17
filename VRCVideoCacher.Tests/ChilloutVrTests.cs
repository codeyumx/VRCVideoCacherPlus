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
            ["--dump-json", "--impersonate=Safari-15.3", "--extractor-args", "youtube:player_client=web", GameUrl],
            GameUrl);

        Assert.Equal(["--dump-json", "--impersonate", "Safari-15.3", "--extractor-args", "youtube:player_client=web"], args);
    }

    [Fact]
    public void DropsOptionsThatRunCommands_AndTheirValues()
    {
        // Any local program can call the API with arguments of its choosing.
        var args = VideoId.BuildChilloutVrArgs(
            ["-j", "--exec", "calc.exe", "--exec=calc.exe", "--exec-before-download", "cmd /c x", "--netrc-cmd", "x", GameUrl],
            GameUrl);

        Assert.Equal(["-j"], args);
    }

    [Fact]
    public void KeepsAValueThatLooksLikeAnOption_WithItsOption()
    {
        // yt-dlp takes the next argument as the value, so "--exec" here is only a format.
        Assert.Equal(["-f", "--exec"], VideoId.BuildChilloutVrArgs(["-f", "--exec", GameUrl], GameUrl));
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

    // ChilloutVR's download command, as its yt-dlp invocation builds it.
    private const string GameCache = @"C:\Users\me\AppData\LocalLow\ChilloutVR\ChilloutVR\yt-dlp-cache";
    private static readonly string[] DownloadArgs =
    [
        "-f", "bv*[height<=1080]+ba", "--merge-output-format", "mp4", "-P", GameCache,
        "-o", "%(id)s.%(ext)s", "--restrict-filenames", "--force-overwrites",
        "--ffmpeg-location", @"C:\Games\ChilloutVR\ChilloutVR_Data\ffmpeg.exe",
        "--js-runtimes", @"deno:C:\Games\ChilloutVR\ChilloutVR_Data\js-runtime.exe", "--no-playlist", GameUrl,
    ];

    [Fact]
    public void FindsTheDownloadFolder_OfADownload()
    {
        Assert.Equal(GameCache, VideoId.GetChilloutVrDownloadPath(DownloadArgs));
    }

    [Fact]
    public void FindsNoDownloadFolder_WhenTheGameOnlyDescribes()
    {
        Assert.Null(VideoId.GetChilloutVrDownloadPath(["--no-playlist", "--dump-json", GameUrl]));
        Assert.Null(VideoId.GetChilloutVrDownloadPath(["-j", "-P", GameCache, GameUrl]));
    }

    [Fact]
    public void DownloadsToTheMappedFolderWithOurTools()
    {
        var args = VideoId.BuildChilloutVrArgs(DownloadArgs, GameUrl, "/home/me/pfx/yt-dlp-cache");

        Assert.Equal(
        [
            "-f", "bv*[height<=1080]+ba", "--merge-output-format", "mp4", "-P", "/home/me/pfx/yt-dlp-cache",
            "-o", "%(id)s.%(ext)s", "--restrict-filenames", "--force-overwrites", "--no-playlist",
        ], args);
    }

    [Theory]
    [InlineData("[youtube] x: Downloading\n[Merger] Merging formats into \"/c/yt-dlp-cache/x.mp4\"\nDeleting original file", "/c/yt-dlp-cache/x.mp4")]
    [InlineData("[download] /c/yt-dlp-cache/x.mp4 has already been downloaded", "/c/yt-dlp-cache/x.mp4")]
    [InlineData("[download] Destination: /c/yt-dlp-cache/x.mp4", null)]
    public void FindsTheFileADownloadEndedIn(string output, string? file)
    {
        Assert.Equal(file, VideoId.FindDownloadedFile(output));
    }

    [Fact]
    public void ReportsACachedFileTheWayYtdlpDoes()
    {
        // ChilloutVR reads the path with \[download\] (?'path'.*?) has already been downloaded
        var download = new VideoId.ChilloutVrDownload(GameCache + @"\", "/host");

        Assert.Equal($@"[download] {GameCache}\dQw4w9WgXcQ.mp4 has already been downloaded",
            download.AlreadyDownloadedLine("dQw4w9WgXcQ.mp4"));
    }
}

// A cached video is described by yt-dlp's generic JSON for the local file, which knows only the
// URL. ChilloutVR shows the title and duration and sizes the screen from width and height, so
// the app fills them in from what it recorded and from the file itself.
public class CachedVideoJsonTests
{
    private const string GenericJson =
        """{"id":"VrnrAaWfDvU","title":"VrnrAaWfDvU","url":"http://localhost:9696/VrnrAaWfDvU.webm","ext":"webm","extractor":"generic"}""";

    [Fact]
    public void FillsInRecordedDetailsAndTheFilesSize()
    {
        var json = VideoId.EnrichCachedVideoJson(GenericJson, "Me at the zoo", "jawed", 19,
            new MediaProbe.MediaInfo(1920, 1080, 18.9));
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;

        Assert.Equal("Me at the zoo", (string?)node["title"]);
        Assert.Equal("jawed", (string?)node["uploader"]);
        Assert.Equal(18.9, (double?)node["duration"]); // the file is what plays
        Assert.Equal(1920, (int?)node["width"]);
        Assert.Equal(1080, (int?)node["height"]);
        Assert.False((bool?)node["is_live"]);
        Assert.Equal("http://localhost:9696/VrnrAaWfDvU.webm", (string?)node["url"]); // still the cache
    }

    [Fact]
    public void FallsBackToTheRecordedDuration_WithoutFfprobe()
    {
        var json = VideoId.EnrichCachedVideoJson(GenericJson, null, null, 212, file: null);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;

        Assert.Equal(212, (double?)node["duration"]);
        Assert.Equal("VrnrAaWfDvU", (string?)node["title"]); // nothing recorded: yt-dlp's stays
    }

    [Fact]
    public void LeavesUnreadableOutputAlone()
    {
        Assert.Equal("not json", VideoId.EnrichCachedVideoJson("not json", "t", null, 1, null));
    }

    [Fact]
    public void ReadsFfprobesSizeAndDuration()
    {
        var info = MediaProbe.Parse("""{"programs":[],"streams":[{"width":1280,"height":720}],"format":{"duration":"212.120000"}}""");
        Assert.Equal(new MediaProbe.MediaInfo(1280, 720, 212.12), info);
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

// Under Proton, ChilloutVR names its download folder by a Windows path inside the game's prefix;
// the application, a Linux program, has to write there and report the game's path back.
public class ProtonPathTests
{
    private const string Prefix = "/home/me/.steam/steam/steamapps/compatdata/661130";

    [Theory]
    [InlineData(@"C:\users\steamuser\AppData\LocalLow\ChilloutVR\ChilloutVR\yt-dlp-cache",
        Prefix + "/pfx/drive_c/users/steamuser/AppData/LocalLow/ChilloutVR/ChilloutVR/yt-dlp-cache")]
    [InlineData(@"c:/users/steamuser/x", Prefix + "/pfx/drive_c/users/steamuser/x")]
    [InlineData(@"Z:\home\me\videos", "/home/me/videos")]
    [InlineData(@"D:\games", null)]
    [InlineData(@"yt-dlp-cache", null)]
    public void MapsTheGamesPathIntoThePrefix(string gamePath, string? hostPath)
    {
        Assert.Equal(hostPath, FileTools.MapProtonPath(gamePath, () => Prefix + "/"));
    }

    [Fact]
    public void MapsNoDriveC_WithoutAPrefix()
    {
        Assert.Null(FileTools.MapProtonPath(@"C:\users\x", () => null));
    }
}
