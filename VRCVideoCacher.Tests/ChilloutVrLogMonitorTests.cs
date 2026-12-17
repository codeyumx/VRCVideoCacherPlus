using VRCVideoCacher.Utils;
using VRCVideoCacher.YTDL;
using Xunit;

namespace VRCVideoCacher.Tests;

// The tracker's sessions are static: tests that use them must not run in parallel.
[CollectionDefinition(Name)]
public class ActiveSessionsCollection
{
    public const string Name = "Active sessions";
}

// ChilloutVR's Player.log, as it reads after a download through the cacher. Its AVPro lines have
// no timestamp, and a world with two players opens the same file twice, with different separators.
[Collection(ActiveSessionsCollection.Name)]
public class ChilloutVrLogMonitorTests
{
    private const string VideoUrl = "https://www.youtube.com/watch?v=CxMWbAdeXKA";

    [Fact]
    public void ShowsAPlayedFileUnderItsVideo_AndClearsOnLeavingTheWorld()
    {
        ActiveStreamTracker.ClearAllSessions();
        ActiveStreamTracker.AssociateUrlInfo(
            ActiveStreamTracker.ChilloutVrFileKey(@"C:\Users\me\AppData\LocalLow\ChilloutVR\ChilloutVR\yt-dlp-cache\CxMWbAdeXKA.mp4"),
            VideoUrl, "The video", "CxMWbAdeXKA", 212);

        ChilloutVrLogMonitor.ParseLogLine(@"[AVProVideo] Opening C:\Users\me\AppData\LocalLow\ChilloutVR\ChilloutVR\yt-dlp-cache\CxMWbAdeXKA.mp4 (offset 0) with API MediaFoundation");
        ChilloutVrLogMonitor.ParseLogLine("[AVProVideo] Using playback path: MF-MediaEngine-Hardware (1280x720@24.00)");
        ChilloutVrLogMonitor.ParseLogLine(@"[AVProVideo] Opening C:/Users/me/AppData/LocalLow/ChilloutVR/ChilloutVR\yt-dlp-cache\CxMWbAdeXKA.mp4 (offset 0) with API MediaFoundation");

        var session = Assert.Single(ActiveStreamTracker.GetActiveSessions());
        Assert.Equal("The video", session.Title);
        Assert.Equal(VideoUrl, session.OriginalUrl);
        Assert.Equal("CxMWbAdeXKA", session.VideoId);
        Assert.Equal(212, session.Duration);
        Assert.False(session.IsLocalStream);

        ChilloutVrLogMonitor.ParseLogLine("2026-12-17 02:16:24 (Instances.MarkInstanceAsLeft:87 | Info) Left the instance Fragmented Recollection of my Year (#615370C)");
        Assert.Empty(ActiveStreamTracker.GetActiveSessions());
    }

    [Fact]
    public void NamesAnUnknownFileByItsName()
    {
        ActiveStreamTracker.ClearAllSessions();

        ChilloutVrLogMonitor.ParseLogLine(@"[AVProVideo] Opening C:\x\yt-dlp-cache\unknown123.mp4 (offset 0) with API MediaFoundation");

        Assert.Equal("unknown123.mp4", Assert.Single(ActiveStreamTracker.GetActiveSessions()).Title);
        ActiveStreamTracker.ClearAllSessions();
    }
}
