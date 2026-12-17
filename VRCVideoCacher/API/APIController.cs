using System.Text;
using EmbedIO;
using EmbedIO.Routing;
using EmbedIO.WebApi;
using VRCVideoCacher.Database;
using VRCVideoCacher.Database.Models;
using VRCVideoCacher.Models;
using VRCVideoCacher.Services;
using VRCVideoCacher.YTDL;
using VRCVideoCacher.Utils;
using VRCVideoCacher.Integrations;
using VRCVideoCacher.Integrations.Hls;
using VRCVideoCacher.Integrations.YouTube;

namespace VRCVideoCacher.API;

public class ApiController : WebApiController
{
    // ponytail: fixed local default; this fork takes no remote config from an upstream server.
    private const int YoutubePrefetchMaxRetries = 7;

    // Defaults true on process start, so the first app launch asks the extension to push
    // fresh cookies. Cleared once valid cookies are received (see ReceiveYoutubeCookies).
    private static volatile bool _cookieRefreshRequested = true;

    // Signal the long-poll endpoint waits on, so a UI refresh request wakes the extension
    // immediately instead of waiting for its next poll. Swapped out atomically each fire.
    private static volatile TaskCompletionSource _refreshSignal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Lets the UI (Cookies panel) ask the new extension to push fresh cookies right now.
    public static void RequestCookieRefresh()
    {
        _cookieRefreshRequested = true;
        var pending = Interlocked.Exchange(ref _refreshSignal,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        pending.TrySetResult();
    }

    // We support two extensions: the original EllyVR/upstream one (unchanged) and our new
    // one (still in development). App-driven refresh is a NEW-extension-only feature — the
    // new extension identifies itself with this header. The old extension never sends it, so
    // its behaviour is completely unaffected: it just POSTs cookies on YouTube visits as before.
    private const string NewExtensionHeader = "X-VRCVideoCacher-Ext";
    private const string NewExtensionId = "VRCVideoCacherPlus";
    private bool IsNewExtension =>
        HttpContext.Request.Headers[NewExtensionHeader] == NewExtensionId;

    // The browser this request came from, for the Cookies panel. The new extension names
    // itself; the old one is identified from its User-Agent where possible.
    private string? RequestBrowser =>
        CookieSource.Identify(HttpContext.Request.Headers[CookieSource.BrowserHeader],
            HttpContext.Request.Headers["User-Agent"]);

    private static readonly Serilog.ILogger Log = Program.Logger.ForContext<ApiController>();

    // [OLD + NEW EXTENSION] CORS preflight for the youtube-cookies POST. Used by BOTH the
    // old/upstream (EllyVR) extension and the new one — do not gate this behind IsNewExtension.
    // Chromium's "Private Network Access" (PNA) policy requires a public origin (youtube.com)
    // to receive Access-Control-Allow-Private-Network: true before it can POST to localhost.
    // Without this OPTIONS handler the preflight is rejected and the extension never sends
    // cookies, regardless of which Chromium-based browser the user has the extension in.
    [Route(HttpVerbs.Options, "/youtube-cookies")]
    [Route(HttpVerbs.Options, "/youtube-cookies/refresh-wait")]
    public Task ReceiveYoutubeCookiesOptions()
    {
        ApplyCorsHeaders();
        HttpContext.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
        HttpContext.Response.Headers["Access-Control-Allow-Headers"] =
            $"Content-Type, {NewExtensionHeader}, {CookieSource.BrowserHeader}";
        HttpContext.Response.Headers["Access-Control-Max-Age"] = "86400";
        HttpContext.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    // [NEW EXTENSION ONLY] Long-poll: the new extension holds this open; it returns "1" the
    // instant the app requests a refresh, or "0" after a timeout so the connection is
    // periodically renewed. This is what makes the UI "Request fresh cookies" button act
    // immediately. The old extension never calls this and gets "0" if it somehow does.
    [Route(HttpVerbs.Get, "/youtube-cookies/refresh-wait")]
    public async Task CookieRefreshWait()
    {
        ApplyCorsHeaders();
        if (!IsNewExtension)
        {
            await HttpContext.SendStringAsync("0", "text/plain", Encoding.UTF8);
            return;
        }

        if (RequestBrowser is { } browser)
            ExtensionPresence.Seen(browser);

        if (!_cookieRefreshRequested)
        {
            var signal = _refreshSignal;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var fired = await Task.WhenAny(signal.Task, Task.Delay(Timeout.Infinite, timeout.Token));
            // signal.Task completing means a refresh was requested; otherwise the delay won.
            if (fired != signal.Task)
            {
                await HttpContext.SendStringAsync("0", "text/plain", Encoding.UTF8);
                return;
            }
        }

        await HttpContext.SendStringAsync("1", "text/plain", Encoding.UTF8);
    }

    // [OLD + NEW EXTENSION] The core cookie-receive endpoint. The old/upstream extension POSTs
    // here with no special header (its behaviour must stay identical); the new extension POSTs
    // the same way plus the X-VRCVideoCacher-Ext header to opt into the refresh-flag lifecycle.
    [Route(HttpVerbs.Post, "/youtube-cookies")]
    public async Task ReceiveYoutubeCookies()
    {
        ApplyCorsHeaders();

        // CORS response headers only control what a browser lets the page read; a no-cors
        // text/plain POST is still delivered, so a foreign origin must be refused here.
        var origin = HttpContext.Request.Headers["Origin"];
        if (!string.IsNullOrEmpty(origin) && !IsAllowedCookieOrigin(origin))
        {
            Log.Warning("Rejected cookie upload from disallowed origin {Origin}.", origin);
            await SendBlockedAsync("Origin not allowed.");
            return;
        }

        using var reader = new StreamReader(HttpContext.OpenRequestStream(), Encoding.UTF8);
        var cookies = await reader.ReadToEndAsync();
        cookies = FilterCookies(cookies);
        if (!Program.IsCookiesValid(cookies))
        {
            Log.Error("Invalid cookies received, maybe you haven't logged in yet, not saving.");
            HttpContext.Response.StatusCode = 400;
            await HttpContext.SendStringAsync("Invalid cookies.", "text/plain", Encoding.UTF8);
            return;
        }

        var browser = RequestBrowser;
        Program.WriteCookieFile(cookies, CookieOrigin.Extension(browser));
        if (!string.IsNullOrEmpty(origin))
            TrustFirstFirefoxExtension(origin);
        // Only the new extension participates in the refresh-flag lifecycle; the old
        // extension's POST is handled identically to before (it never touches this flag).
        if (IsNewExtension)
        {
            _cookieRefreshRequested = false;
            if (browser != null)
                ExtensionPresence.Seen(browser);
        }

        HttpContext.Response.StatusCode = 200;
        await HttpContext.SendStringAsync("Cookies received.", "text/plain", Encoding.UTF8);

        Log.Information("Received Youtube cookies from browser extension ({Browser}).", browser ?? "unknown browser");
        Program.NotifyCookiesUpdated();
        if (!ConfigManager.Config.YtdlpUseCookies)
            Log.Warning("Config is NOT set to use cookies from browser extension.");
    }

    // Origins that legitimately talk to the cookie endpoints: a YouTube page or one of our
    // extensions. Any other installed extension must not be able to replace the cookie file.
    private static readonly string[] AllowedCookieOrigins =
    [
        "https://www.youtube.com",
        "https://youtube.com",
        "https://m.youtube.com",
        "https://music.youtube.com",
        "https://studio.youtube.com",
        // Upstream extension (Chrome Web Store).
        "chrome-extension://kfgelknbegappcajiflgfbjbdpbpokge",
        // Plus extension: the id of the "key" in BrowserExtension/chrome/manifest.json.
        "chrome-extension://jeoihiakhglcdnoodjonofgnhihbnmin"
    ];

    private const string FirefoxExtensionScheme = "moz-extension://";
    private static readonly Lock FirefoxTrustLock = new();

    // Firefox gives every install a random moz-extension UUID, so it cannot be pinned in
    // advance: the first one to deliver valid cookies is trusted, and others are refused
    // until the user clears TrustedFirefoxExtensionOrigin in the config.
    private static bool IsAllowedCookieOrigin(string origin) =>
        IsAllowedCookieOrigin(origin, ConfigManager.Config.TrustedFirefoxExtensionOrigin);

    internal static bool IsAllowedCookieOrigin(string origin, string trustedFirefoxOrigin)
    {
        if (AllowedCookieOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            return true;
        if (!origin.StartsWith(FirefoxExtensionScheme, StringComparison.OrdinalIgnoreCase))
            return false;
        return string.IsNullOrEmpty(trustedFirefoxOrigin) ||
               string.Equals(trustedFirefoxOrigin, origin, StringComparison.OrdinalIgnoreCase);
    }

    private static void TrustFirstFirefoxExtension(string origin)
    {
        if (!origin.StartsWith(FirefoxExtensionScheme, StringComparison.OrdinalIgnoreCase))
            return;
        lock (FirefoxTrustLock)
        {
            if (!string.IsNullOrEmpty(ConfigManager.Config.TrustedFirefoxExtensionOrigin))
                return;
            ConfigManager.Config.TrustedFirefoxExtensionOrigin = origin;
            ConfigManager.TrySaveConfig();
        }
        Log.Information("Trusting Firefox extension {Origin} for cookie uploads; other Firefox extensions are now refused.", origin);
    }

    private void ApplyCorsHeaders()
    {
        var requestOrigin = HttpContext.Request.Headers["Origin"] ?? string.Empty;

        // Previously echoed back whatever Origin arrived, so any page the user happened to
        // be visiting could POST a cookie file at us and overwrite the real one. Only the
        // origins that actually host the extension are answered now.
        if (string.IsNullOrEmpty(requestOrigin) || !IsAllowedCookieOrigin(requestOrigin))
            return;

        HttpContext.Response.Headers["Access-Control-Allow-Origin"] = requestOrigin;
        HttpContext.Response.Headers["Vary"] = "Origin";

        // Required for Chromium's Private Network Access (PNA) policy: allows a
        // public origin (youtube.com) to POST to a private address (localhost).
        HttpContext.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
    }

    private static string FilterCookies(string cookies)
    {
        var lines = cookies.Split('\n');
        var filtered = lines.Where(line =>
        {
            var parts = line.Split('\t');
            // Netscape cookie format: domain flag path secure expiration name value
            // Skip lines where the cookie name (index 5) starts with "ST-"
            // Breaks YT cookie checks otherwise, seems to be a mostly firefox issue.
            return parts.Length < 6 || !parts[5].StartsWith("ST-", StringComparison.Ordinal);
        });
        return string.Join('\n', filtered);
    }

    // An empty 200 means "nothing to resolve, play the URL as-is" — which is precisely what
    // the Direct and bypass paths want, and precisely wrong for a block: the game happily
    // plays a direct .mp4 without any help from us, so an empty body blocks nothing. Only a
    // non-2xx makes yt-dlp-stub exit non-zero, which is the signal that actually stops
    // playback. Callers that mean "bypass" must keep sending an empty 200.
    private async Task SendBlockedAsync(string reason)
    {
        HttpContext.Response.StatusCode = 403;
        await HttpContext.SendStringAsync(reason, "text/plain", Encoding.UTF8);
    }

    /// <summary>
    /// The only legitimate caller of /getvideo is yt-dlp-stub, a plain HTTP client with no
    /// browser context. A cross-origin GET from a web page needs no preflight, so without
    /// this check any site the user visits could drive the resolver: make the application
    /// fetch arbitrary URLs, queue downloads and write into the cache. It could not read
    /// the responses, but it would not need to.
    ///
    /// Sec-Fetch-Site: none means the user typed the URL themselves, which is deliberate
    /// and cannot be triggered by a third party, so that case is allowed through.
    /// </summary>
    private bool IsBrowserOriginatedRequest()
    {
        if (!string.IsNullOrEmpty(HttpContext.Request.Headers["Origin"]))
            return true;

        var fetchSite = HttpContext.Request.Headers["Sec-Fetch-Site"];
        return !string.IsNullOrEmpty(fetchSite) &&
               !string.Equals(fetchSite, "none", StringComparison.OrdinalIgnoreCase);
    }

    [Route(HttpVerbs.Get, "/getvideo")]
    public async Task GetVideo()
    {
        if (IsBrowserOriginatedRequest())
        {
            Log.Warning("Rejecting browser-originated request to /getvideo.");
            HttpContext.Response.StatusCode = 403;
            await HttpContext.SendStringAsync("This endpoint is not callable from a browser.", "text/plain", Encoding.UTF8);
            return;
        }

        // No quote-mangling here any more: yt-dlp arguments go through ArgumentList, so a
        // quote in a URL can no longer break out of the command line. The old
        // Replace("\"", "%22") was the single guard for the whole application and it also
        // corrupted any URL that legitimately contained one.
        var requestUrl = Request.QueryString["url"]?.Trim();
        var avPro = string.Compare(Request.QueryString["avpro"], "true", StringComparison.OrdinalIgnoreCase) == 0;
        var source = Request.QueryString["source"];
        var isChilloutVr = source == "chilloutvr";
        IReadOnlyList<string> chilloutVrArgs = Request.QueryString["args"]?.Split('\n') ?? [];

        if (string.IsNullOrEmpty(requestUrl))
        {
            Log.Warning("No URL provided.");
            await HttpContext.SendStringAsync("No URL provided.", "text/plain", Encoding.UTF8);
            return;
        }

        Log.Information("Request URL: {URL}", requestUrl);

        // ChilloutVR either resolves a video (--dump-json) or downloads it into its own cache
        // folder (-P) and plays the file yt-dlp reports.
        VideoId.ChilloutVrDownload? chilloutVrDownload = null;
        if (isChilloutVr && VideoId.GetChilloutVrDownloadPath(chilloutVrArgs) is { } gameDownloadPath)
        {
            if (FileTools.ToChilloutVrHostPath(gameDownloadPath) is not { } hostDownloadPath)
            {
                Log.Warning("Cannot map ChilloutVR's download folder {Path} to this machine.", gameDownloadPath);
                HttpContext.Response.StatusCode = 500;
                await HttpContext.SendStringAsync($"Cannot map download folder {gameDownloadPath}", "text/plain", Encoding.UTF8);
                return;
            }
            chilloutVrDownload = new VideoId.ChilloutVrDownload(gameDownloadPath, hostDownloadPath);
        }

        // Evaluate URL against Rules Engine
        var evalResult = RuleEngine.EvaluateUrl(requestUrl);
        if (evalResult.MatchedRule != null)
        {
            Log.Information("Rule matched '{RuleName}' -> Action: {Action}, FinalURL: '{FinalUrl}'",
                evalResult.MatchedRule.Name, evalResult.Action, evalResult.FinalUrl);

            switch (evalResult.Action)
            {
                case RuleAction.Block:
                    Log.Warning("URL blocked by rule '{RuleName}': {URL}", evalResult.MatchedRule.Name, requestUrl);
                    await SendBlockedAsync($"Blocked by VRCVideoCacher rule '{evalResult.MatchedRule.Name}'.");
                    return;

                case RuleAction.Direct:
                    ActiveStreamTracker.AssociateUrlInfo(evalResult.FinalUrl, requestUrl, requestUrl, null, null);
                    if (isChilloutVr)
                    {
                        await SendChilloutVrAsync(chilloutVrArgs, requestUrl, evalResult.FinalUrl, chilloutVrDownload);
                        return;
                    }
                    Log.Information("URL set to Direct (bypass caching) by rule '{RuleName}': {URL}", evalResult.MatchedRule.Name, evalResult.FinalUrl);
                    await HttpContext.SendStringAsync(string.Empty, "text/plain", Encoding.UTF8);
                    return;

                case RuleAction.Redirect:
                    ActiveStreamTracker.AssociateUrlInfo(evalResult.RedirectUrl, requestUrl, requestUrl, null, null);
                    if (isChilloutVr)
                    {
                        await SendChilloutVrAsync(chilloutVrArgs, requestUrl, evalResult.RedirectUrl, chilloutVrDownload);
                        return;
                    }
                    Log.Information("URL redirected by rule '{RuleName}' to: {RedirectUrl}", evalResult.MatchedRule.Name, evalResult.RedirectUrl);
                    await HttpContext.SendStringAsync(evalResult.RedirectUrl, "text/plain", Encoding.UTF8);
                    return;

                case RuleAction.Resolve:
                case RuleAction.Rewrite:
                default:
                    requestUrl = evalResult.FinalUrl;
                    break;
            }
        }

        // Hand over the evaluation itself: GetVideoId would otherwise run the rules again
        // on their own output, applying Rewrite rules twice.
        var videoInfo = await VideoId.GetVideoId(evalResult, avPro);
        if (videoInfo == null)
        {
            Log.Information("Failed to get Video Info for URL: {URL}", requestUrl);
            // An empty reply lets VRChat play the URL itself; ChilloutVR needs yt-dlp's output.
            if (isChilloutVr)
                await SendChilloutVrAsync(chilloutVrArgs, requestUrl, requestUrl, chilloutVrDownload);
            return;
        }
        DatabaseManager.AddPlayHistory(videoInfo);
        var dbCache = DatabaseManager.GetVideoInfoCache(videoInfo.VideoId);

        if (source == "resonite")
        {
            Log.Information("Request sent from resonite sending json.");
            await HttpContext.SendStringAsync(await VideoId.GetURLResonite(videoInfo.VideoUrl), "text/plain", Encoding.UTF8);
            return;
        }

        if (isChilloutVr)
        {
            await RespondToChilloutVrAsync(videoInfo, evalResult, chilloutVrArgs, requestUrl, chilloutVrDownload, dbCache);
            return;
        }

        var (isCached, filePath, fileName) = GetCachedFile(videoInfo.VideoId, avPro);
        if (isCached)
        {
            // LRU bookkeeping only — the file may be open for serving or mid-eviction, and
            // failing to stamp it is not a reason to fail the request.
            try { File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow); }
            catch (Exception ex) { Log.Debug("Could not stamp {File}: {Err}", fileName, ex.Message); }
            DatabaseManager.UpdateVideoWatchStats(videoInfo.VideoId);
            var url = $"{ConfigManager.Config.YtdlpWebServerUrl}/{fileName}";
            ActiveStreamTracker.AssociateUrlInfo(url, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
            Log.Information("Responding with Cached URL: {URL}", url);
            await HttpContext.SendStringAsync(url, "text/plain", Encoding.UTF8);
            return;
        }

        if (string.IsNullOrEmpty(videoInfo.VideoId))
        {
            ActiveStreamTracker.AssociateUrlInfo(videoInfo.VideoUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
            Log.Information("Failed to get Video ID: Bypassing.");
            await HttpContext.SendStringAsync(string.Empty, "text/plain", Encoding.UTF8);
            return;
        }

        if (ConfigManager.Config.CacheOnly)
        {
            ActiveStreamTracker.AssociateUrlInfo(videoInfo.VideoUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
            Log.Information("Cache Only Mode Enabled: Bypassing.");
            await HttpContext.SendStringAsync(string.Empty, "text/plain", Encoding.UTF8);
            return;
        }

        // HLS manifests play natively in AVPro / VRChat's video player — yt-dlp's generic
        // extractor would just return the same URL (or fail), so skip the extra process.
        // We still queue the download below so it gets cached in the background.
        if (videoInfo.UrlType == UrlType.Hls)
        {
            ActiveStreamTracker.AssociateUrlInfo(videoInfo.VideoUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
            Log.Information("HLS URL: passing through without yt-dlp resolution.");
            await HttpContext.SendStringAsync(string.Empty, "text/plain", Encoding.UTF8);
            ActiveStreamTracker.RecordActivity(videoInfo.VideoId, dbCache?.Duration);

            // The manifest probe started in HlsIntegration.GetVideoInfo runs while VRChat is
            // already loading; join it now for the title, the duration and the cache gate.
            var (probedTitle, probedDuration) = await HlsIntegration.GetProbedDetailsAsync(videoInfo.VideoUrl);
            var hlsDuration = dbCache?.Duration ?? probedDuration;

            // First play (or one whose earlier probe found no duration): the session was
            // registered before the probe finished, so fill in what it found.
            if (dbCache?.Title == null || dbCache.Duration == null)
            {
                ActiveStreamTracker.AssociateUrlInfo(videoInfo.VideoUrl, videoInfo.VideoUrl,
                    dbCache?.Title ?? probedTitle ?? videoInfo.VideoUrl, videoInfo.VideoId, hlsDuration);
                ActiveStreamTracker.RecordActivity(videoInfo.VideoId, hlsDuration);
            }

            if (ConfigManager.Config.CacheHlsPlaylists && IsHlsCacheable(videoInfo, hlsDuration))
                VideoDownloader.QueueDownload(videoInfo);
            return;
        }

        var (response, success) = await VideoId.GetUrl(videoInfo, avPro);
        if (!success)
        {
            Log.Warning("Get URL: {Error}", response);
            // only send the error back if it's for YouTube, otherwise let it play the request URL normally
            if (videoInfo.UrlType == UrlType.YouTube)
            {
                HttpContext.Response.StatusCode = 500;
                await HttpContext.SendStringAsync(response, "text/plain", Encoding.UTF8);
                return;
            }
            response = string.Empty;
        }

        // The StartsWith("https://manifest.googlevideo.com") that used to sit here was
        // subsumed by the Contains check on the same line.
        if (videoInfo.UrlType == UrlType.YouTube ||
            videoInfo.VideoUrl.Contains("googlevideo.com"))
        {
            var isPrefetchSuccessful = await VideoTools.Prefetch(response, YoutubePrefetchMaxRetries);

            // One fresh resolve when the URL is refused: googlevideo hands out URLs that 403,
            // and a second yt-dlp run often returns one that plays. Before, this only happened
            // for AVPro, and a 403 didn't even count as a failed prefetch.
            if (!isPrefetchSuccessful)
            {
                Log.Warning(avPro
                    ? "Prefetch failed with AVPro, retrying without AVPro."
                    : "Prefetch failed, resolving the video once more.");
                avPro = false;
                var (retryResponse, retrySuccess) = await VideoId.GetUrl(videoInfo, avPro);
                if (retrySuccess)
                {
                    response = retryResponse;
                    if (!await VideoTools.Prefetch(response, YoutubePrefetchMaxRetries))
                        Log.Warning("Prefetch failed again for {VideoId}; the video may not play.", videoInfo.VideoId);
                }
            }
        }

        var cachedDuration = DatabaseManager.GetVideoInfoCache(videoInfo.VideoId)?.Duration;
        var finalUrl = string.IsNullOrEmpty(response) ? videoInfo.VideoUrl : response;
        ActiveStreamTracker.AssociateUrlInfo(finalUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, cachedDuration);
        Log.Information("Responding with URL: {URL}", response);
        await HttpContext.SendStringAsync(response, "text/plain", Encoding.UTF8);

        TrackAndQueueDownload(videoInfo, evalResult, avPro, cachedDuration);
    }

    /// <summary>
    /// ChilloutVR reads yt-dlp's output rather than a bare URL. A cached video is described
    /// by running ChilloutVR's yt-dlp arguments on the cache file's URL, which yields the JSON
    /// yt-dlp gives for any direct video link, or, when ChilloutVR downloads, copied into its
    /// download folder and reported the way yt-dlp reports a file already there. Anything else
    /// gets ChilloutVR's own request, and is then queued for caching like a VRChat play.
    /// </summary>
    private async Task RespondToChilloutVrAsync(VideoInfo videoInfo, RuleEvaluationResult evalResult,
        IReadOnlyList<string> gameArgs, string gameUrl, VideoId.ChilloutVrDownload? download, VideoInfoCache? dbCache)
    {
        // A download must be the mp4 ChilloutVR asks for (--merge-output-format mp4). A
        // description plays through AVPro, like VRChat's AVPro players: either format will do.
        var (isCached, filePath, fileName) = GetCachedFile(videoInfo.VideoId, avPro: download == null);
        if (isCached)
        {
            try { File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow); }
            catch (Exception ex) { Log.Debug("Could not stamp {File}: {Err}", fileName, ex.Message); }
            DatabaseManager.UpdateVideoWatchStats(videoInfo.VideoId);
            var cachedUrl = $"{ConfigManager.Config.YtdlpWebServerUrl}/{fileName}";
            ActiveStreamTracker.AssociateUrlInfo(cachedUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
            if (download != null)
            {
                if (await CopyIntoChilloutVrAsync(filePath, fileName, download))
                {
                    // Now Playing finds the file ChilloutVR opens by its name.
                    ActiveStreamTracker.AssociateUrlInfo(ActiveStreamTracker.ChilloutVrFileKey(fileName), videoInfo.VideoUrl,
                        dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, dbCache?.Duration);
                    Log.Information("Gave ChilloutVR the cached file {File}.", fileName);
                    await HttpContext.SendStringAsync(download.AlreadyDownloadedLine(fileName), "text/plain", Encoding.UTF8);
                    return;
                }
                Log.Warning("Could not copy the cached file for ChilloutVR; downloading {URL} instead.", videoInfo.VideoUrl);
            }
            else
            {
                Log.Information("Responding to ChilloutVR with Cached URL: {URL}", cachedUrl);
                var file = await MediaProbe.ProbeAsync(filePath);
                if ((await SendChilloutVrAsync(gameArgs, gameUrl, cachedUrl, null, reportFailure: false,
                        json => VideoId.EnrichCachedVideoJson(json, dbCache?.Title, dbCache?.Author, dbCache?.Duration, file))).Sent)
                    return;
                Log.Warning("yt-dlp could not describe the cached file; resolving {URL} instead.", videoInfo.VideoUrl);
            }
        }

        var cachedDuration = dbCache?.Duration;
        ActiveStreamTracker.AssociateUrlInfo(videoInfo.VideoUrl, videoInfo.VideoUrl, dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, cachedDuration);
        var (sent, downloadedFile) = await SendChilloutVrAsync(gameArgs, gameUrl, videoInfo.VideoUrl, download);
        if (downloadedFile != null)
            ActiveStreamTracker.AssociateUrlInfo(ActiveStreamTracker.ChilloutVrFileKey(downloadedFile), videoInfo.VideoUrl,
                dbCache?.Title ?? videoInfo.VideoUrl, videoInfo.VideoId, cachedDuration);
        if (!sent || isCached)
            return;

        // Same cache gates as a VRChat play: no ID to cache under, cache-only mode, and HLS,
        // whose cacheability needs the manifest probe the VRChat path runs.
        if (string.IsNullOrEmpty(videoInfo.VideoId) || ConfigManager.Config.CacheOnly || videoInfo.UrlType == UrlType.Hls)
            return;
        // The game has just downloaded the video through our yt-dlp: cache that file rather
        // than download it again. The queue is the fallback, and skips a video now cached.
        // Off the request, so the game is not kept waiting for the copy.
        if (downloadedFile != null && videoInfo.UrlType == UrlType.YouTube &&
            videoInfo.VideoId != YouTubeIntegration.LiveVideoId && evalResult.MatchedRule?.Cache == true)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await VideoDownloader.TryImportDownloadAsync(videoInfo.VideoId, downloadedFile);
                    TrackAndQueueDownload(videoInfo, evalResult, avPro: false, cachedDuration);
                }
                catch (Exception ex)
                {
                    Log.Warning("Caching {VideoId} after ChilloutVR's download failed: {Error}", videoInfo.VideoId, ex.Message);
                }
            });
            return;
        }
        TrackAndQueueDownload(videoInfo, evalResult, avPro: false, cachedDuration);
    }

    /// <summary>
    /// Copies a cached file into ChilloutVR's download folder. The copy goes to a temporary
    /// name first, so the game never sees a partial file under the real one, and on failure
    /// only that temporary file, which this method created, is removed.
    /// </summary>
    private static async Task<bool> CopyIntoChilloutVrAsync(string filePath, string fileName, VideoId.ChilloutVrDownload download)
    {
        var target = Path.Join(download.HostPath, fileName);
        var partial = $"{target}.vrcvideocacher.part";
        try
        {
            // Already handed over on an earlier play. Replacing it would fail anyway while the
            // game still has it open, which a replay of the same video does.
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(filePath).Length)
                return true;
            Directory.CreateDirectory(download.HostPath);
            await using (var source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            await using (var destination = new FileStream(partial, FileMode.Create, FileAccess.Write))
                await source.CopyToAsync(destination);
            // ChilloutVR asks yt-dlp to --force-overwrites its own copy of this video.
            File.Move(partial, target, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("Copying {File} to {Folder} failed: {Error}", fileName, download.HostPath, ex.Message);
            try { File.Delete(partial); }
            catch (Exception deleteEx) { Log.Debug("Could not remove {File}: {Err}", partial, deleteEx.Message); }
            return false;
        }
    }

    /// <summary>
    /// Sends ChilloutVR what yt-dlp prints for <paramref name="url"/> with ChilloutVR's
    /// arguments: the JSON, or for a <paramref name="download"/> the downloaded file's path. A
    /// failure is sent back as an error, which the stub reports to ChilloutVR, unless
    /// <paramref name="reportFailure"/> is false so the caller can try another URL. For a
    /// download, DownloadedFile is the file it ended in, on this machine.
    /// </summary>
    private async Task<(bool Sent, string? DownloadedFile)> SendChilloutVrAsync(IReadOnlyList<string> gameArgs,
        string gameUrl, string url, VideoId.ChilloutVrDownload? download, bool reportFailure = true,
        Func<string, string>? transform = null)
    {
        var (output, error, exitCode, downloadedFile) = await VideoId.RunForChilloutVrAsync(gameArgs, gameUrl, url, download);
        if (exitCode == 0 && !string.IsNullOrEmpty(output))
        {
            await HttpContext.SendStringAsync(transform?.Invoke(output) ?? output,
                download == null ? "application/json" : "text/plain", Encoding.UTF8);
            return (true, downloadedFile);
        }

        Log.Warning("yt-dlp failed for ChilloutVR on {URL}: {Error}", url, error.Trim());
        if (reportFailure)
        {
            HttpContext.Response.StatusCode = 500;
            await HttpContext.SendStringAsync(error, "text/plain", Encoding.UTF8);
        }
        return (false, null);
    }

    /// <summary>
    /// After a play has been answered: records the activity that defers background
    /// downloads, fetches YouTube metadata, and queues the video for caching when its rule
    /// allows and it is not already cached.
    /// </summary>
    private static void TrackAndQueueDownload(VideoInfo videoInfo, RuleEvaluationResult evalResult, bool avPro,
        double? cachedDuration)
    {
        // Don't attempt to cache if its a livestream
        if (videoInfo.VideoId == YouTubeIntegration.LiveVideoId)
            return;

        // Record activity immediately with whatever duration we already have cached,
        // so download deferral and queueing are never blocked by a slow yt-dlp call.
        ActiveStreamTracker.RecordActivity(videoInfo.VideoId, cachedDuration);

        // Trigger background metadata resolution (fast oEmbed title & duration)
        if (videoInfo.UrlType == UrlType.YouTube)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // The token, not just a WaitAsync, so timing out also kills yt-dlp
                    // instead of leaving it running in the background.
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var duration = await VideoId.FetchAndCacheYouTubeMetadataAsync(videoInfo.VideoId, cts.Token);
                    if (duration is > 0)
                        ActiveStreamTracker.RecordActivity(videoInfo.VideoId, duration);
                }
                catch (OperationCanceledException)
                {
                    Log.Warning("Metadata fetch for {VideoId} timed out, using fallback duration.", videoInfo.VideoId);
                }
                catch (Exception ex)
                {
                    Log.Warning("Background metadata fetch for {VideoId} failed: {Error}", videoInfo.VideoId, ex.Message);
                }
            });
        }

        // check if file is cached again to handle race condition
        var (isCached, _, _) = GetCachedFile(videoInfo.VideoId, avPro);
        if (!isCached && evalResult.MatchedRule?.Cache == true)
        {
            VideoDownloader.QueueDownload(videoInfo);
        }
    }

    // HLS playlists are only cacheable if the probe observed an #EXT-X-ENDLIST and parsed a
    // finite duration under the configured max — otherwise yt-dlp may sit on a live stream.
    // Raw MPEG-TS streams are progressive single-file downloads: a finite Content-Length is
    // the equivalent "this is a complete video, not a live feed" signal.
    private static bool IsHlsCacheable(VideoInfo videoInfo, double? cachedDuration)
    {
        var probe = HlsIntegration.TryGetCachedProbe(videoInfo.VideoUrl);
        if (probe is null)
        {
            Log.Information("HLS {VideoId}: skipping cache — probe result unavailable.", videoInfo.VideoId);
            return false;
        }
        if (probe.Value.IsTransportStream)
        {
            if (probe.Value.ContentLength is not > 0)
            {
                Log.Information("MPEG-TS {VideoId}: skipping cache — no Content-Length (likely a live stream).", videoInfo.VideoId);
                return false;
            }
            return true;
        }
        if (!probe.Value.IsComplete)
        {
            Log.Information("HLS {VideoId}: skipping cache — manifest is live or incomplete (no #EXT-X-ENDLIST).", videoInfo.VideoId);
            return false;
        }
        var duration = probe.Value.Duration ?? cachedDuration;
        if (duration is not > 0)
        {
            Log.Information("HLS {VideoId}: skipping cache — no parsed duration.", videoInfo.VideoId);
            return false;
        }
        var maxMinutes = ConfigManager.Config.CacheHlsMaxLength;
        if (maxMinutes > 0 && duration > maxMinutes * 60)
        {
            Log.Information("HLS {VideoId}: skipping cache — {Min:F1}min exceeds max {Max}min.",
                videoInfo.VideoId, duration.Value / 60.0, maxMinutes);
            return false;
        }
        return true;
    }

    private static (bool isCached, string filePath, string fileName) GetCachedFile(string videoId, bool avPro)
    {
        var ext = avPro ? "webm" : "mp4";
        var fileName = $"{videoId}.{ext}";
        var filePath = Path.Join(CacheManager.CachePath, fileName);
        var isCached = File.Exists(filePath) && EnsureValidOrEvict(filePath, fileName);
        if (avPro && !isCached)
        {
            // retry with .mp4
            fileName = $"{videoId}.mp4";
            filePath = Path.Join(CacheManager.CachePath, fileName);
            isCached = File.Exists(filePath) && EnsureValidOrEvict(filePath, fileName);
        }
        return (isCached, filePath, fileName);
    }

    // If a cache file fails sanity checks (size/magic), drop it so the next play
    // re-resolves and re-downloads instead of serving the same broken bytes forever.
    private static bool EnsureValidOrEvict(string filePath, string fileName)
    {
        if (VideoFileValidator.IsLikelyValidVideo(filePath))
            return true;

        Log.Warning("Evicting invalid cache entry {File} on read.", fileName);
        try { CacheManager.DeleteCacheItem(fileName); }
        catch (Exception ex) { Log.Warning("Failed to evict {File}: {Err}", fileName, ex.Message); }
        return false;
    }
}