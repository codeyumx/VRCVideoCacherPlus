using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Serilog;
using VRCVideoCacher.Database;
using VRCVideoCacher.Database.Models;
using VRCVideoCacher.Models;
using VRCVideoCacher.Utils;
using VRCVideoCacher.Integrations;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace VRCVideoCacher.YTDL;

public class VideoId
{
    private static readonly ILogger Log = Program.Logger.ForContext<VideoId>();
    private static readonly HashSet<string> YouTubeHosts = ["youtube.com", "youtu.be", "www.youtube.com", "m.youtube.com", "music.youtube.com"];

    internal static Uri? ToUri(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;

    internal static string HashUrl(string url)
    {
        return Convert.ToBase64String(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(url)))
            .Replace("/", "")
            .Replace("+", "")
            .Replace("=", "");
    }

    /// <summary>
    /// Errors that no alternative client, format or cookie state can fix.
    ///
    /// Every retry is another yt-dlp launch — a ~15 MB Python bundle with a second or two of
    /// startup — and VRChat is blocked on the resolve the whole time. A failing video could
    /// otherwise take four launches: the AVPro attempt, the non-AVPro retry, the android
    /// fallback, and ApiController's own post-prefetch retry. For a deleted or private video
    /// none of them was ever going to succeed.
    /// </summary>
    internal static bool IsTerminalFailure(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return false;

        string[] markers =
        [
            "Video unavailable",
            "Private video",
            "This video has been removed",
            "video has been removed",
            "members-only",
            "join this channel",
            "does not exist",
            "has been terminated",
            "Incomplete YouTube ID",
            "Unsupported URL",
            "is not a valid URL",
            "Video not available"
        ];

        return markers.Any(marker => error.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(string Output, string Error, int ExitCode)> RunYtdlpAsync(List<string> args, string url, bool includeCookies = true, CancellationToken ct = default)
    {
        // GenerateYtdlArgs appends to the list it is given, so build on a copy: callers
        // retry with the same args, and reusing the list stacked a second "-- url" (and
        // every flag after it) onto the retry.
        // "--" so a URL that happens to start with a dash is never taken for a flag.
        // Metadata runs have no use for progress output.
        var arguments = YtdlManager.GenerateYtdlArgs([.. args, "--no-progress"], ["--", url], includeCookies);
        Log.Information("Starting yt-dlp with args: {args:l}", string.Join(' ', arguments));
        var (output, error, exitCode) = await ProcessRunner.RunAsync(YtdlManager.YtdlPath, arguments, ct);
        Log.Information("Finished yt-dlp");
        return (output, error, exitCode);
    }

    public static Task<VideoInfo?> GetVideoId(string url, bool avPro) =>
        GetVideoId(Services.RuleEngine.EvaluateUrl(url), avPro);

    /// <summary>
    /// Resolves the URL a rule evaluation settled on. Callers that act on the evaluation
    /// themselves (ApiController handles Block/Direct/Redirect) pass it in rather than the
    /// URL, so the rules — Rewrites in particular — are not applied a second time to their
    /// own output.
    /// </summary>
    public static async Task<VideoInfo?> GetVideoId(Services.RuleEvaluationResult evaluation, bool avPro)
    {
        // FinalUrl carries the output of Rewrite and Redirect rules; resolving the URL as
        // given ignored them for every caller but ApiController.
        var url = evaluation.FinalUrl.Trim();
        // A rule that forces an integration is matched before the integration rewriters
        // run: redirect-walking in particular would move the URL off the rule's pattern.
        var matchedRule = evaluation.MatchedRule;
        if (string.IsNullOrEmpty(matchedRule.Integration))
        {
            var rewritten = await IntegrationRegistry.ApplyRewrites(url);
            if (rewritten != url)
            {
                url = rewritten;
                matchedRule = Services.RuleEngine.EvaluateUrl(url).MatchedRule;
            }
        }

        var uri = ToUri(url);
        if (uri == null) return null;

        var handler = await IntegrationRegistry.ResolveAsync(url, uri, matchedRule);
        return handler == null ? null : await handler.GetVideoInfo(url, uri, avPro);
    }

    /// <summary>
    /// Fetches YouTube video metadata (duration, title, etc.) via yt-dlp -j and caches it.
    /// Returns the duration in seconds, or null if it couldn't be fetched.
    /// This is called in the streaming path so that ActiveStreamTracker knows how long
    /// to defer cache downloads.
    /// </summary>
    public static async Task<double?> FetchAndCacheYouTubeMetadataAsync(string videoId, CancellationToken ct = default)
    {
        // A channel's /live page has no video id of its own: "live" would be fetched as
        // watch?v=live and cached under a key every live channel shares.
        if (videoId == Integrations.YouTube.YouTubeIntegration.LiveVideoId)
            return null;

        // Check if we already have duration cached
        var existing = DatabaseManager.GetVideoInfoCache(videoId);
        if (existing?.Duration is > 0)
            return existing.Duration;

        // Fast oEmbed lookup so a title appears immediately, overlapped with the slower yt-dlp
        // call below rather than run ahead of it. Deliberately after the cache check: it used
        // to run first, so every call made an HTTP round trip to YouTube even when the answer
        // was already known. GetVideoTitleAsync caches what it finds and never throws.
        var titleTask = Integrations.YouTube.YouTubeMetadataService.GetVideoTitleAsync(videoId);

        try
        {
            var url = $"https://www.youtube.com/watch?v={videoId}";
            var args = new List<string>
            {
                "-j",
                "--skip-download",
                // Only title and duration are wanted. Without this, a client that offers no
                // playable format failed the whole lookup with "Requested format is not
                // available" — on every play, with older yt-dlp builds.
                "--ignore-no-formats-error",
                "--impersonate", "safari",
                "--extractor-args", "youtube:player_client=web"
            };

            var (rawData, error, exitCode) = await RunYtdlpAsync(args, url, includeCookies: true, ct);
            if ((exitCode != 0 || string.IsNullOrEmpty(rawData)) && !IsTerminalFailure(error) &&
                !error.Contains("Requested format is not available", StringComparison.Ordinal))
            {
                // Worth one retry: expired or rejected cookies make yt-dlp fail in a way a
                // cookie-less request often survives. Pointless for a deleted video, or for a
                // format error, which has nothing to do with cookies and only adds a YouTube hit.
                Log.Warning("Metadata fetch with cookies failed for {VideoId} ({Error}). Retrying without cookies...", videoId, error.Trim());
                (rawData, error, exitCode) = await RunYtdlpAsync(args, url, includeCookies: false, ct);
            }

            if (exitCode != 0 || string.IsNullOrEmpty(rawData))
            {
                Log.Warning("Failed to fetch metadata for {VideoId}: {Error}", videoId, error);
                return null;
            }

            var data = JsonSerializer.Deserialize(rawData, VideoIdJsonContext.Default.YtdlpVideoInfo);
            if (data?.Duration is null)
                return null;

            // Both write the same new row; AddVideoInfoCache is find-then-add, so let the
            // oEmbed write land first instead of racing it into a key collision.
            await titleTask;
            DatabaseManager.AddVideoInfoCache(new VideoInfoCache
            {
                Id = data.Id ?? videoId,
                Title = data.Name,
                Author = data.Author,
                Duration = data.Duration,
                Type = UrlType.YouTube
            });

            Log.Information("Cached metadata for {VideoId}: duration={Duration}s", videoId, data.Duration);
            return data.Duration;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The caller's timeout; yt-dlp has already been killed. Let the caller report it.
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning("Failed to fetch metadata for {VideoId}: {Error}", videoId, ex.Message);
            return null;
        }
    }

    public static async Task<(string VideoId, string? SkipReason)> TryGetYouTubeVideoId(string url)
    {
        var args = new List<string> { "-j" };

        var (rawData, error, exitCode) = await RunYtdlpAsync(args, url, includeCookies: true);
        if ((exitCode != 0 || string.IsNullOrEmpty(rawData)) && IsTerminalFailure(error))
            throw new Exception($"yt-dlp metadata fetch failed: {error.Trim()}");

        if (exitCode != 0 || string.IsNullOrEmpty(rawData))
        {
            Log.Warning("TryGetYouTubeVideoId with cookies failed ({Error}). Retrying without cookies...", error.Trim());
            var (fallbackData, fallbackError, fallbackExitCode) = await RunYtdlpAsync(new List<string> { "-j" }, url, includeCookies: false);
            if (fallbackExitCode != 0 || string.IsNullOrEmpty(fallbackData))
            {
                throw new Exception($"yt-dlp metadata fetch failed: {fallbackError.Trim()}");
            }
            rawData = fallbackData;
        }

        if (string.IsNullOrEmpty(rawData))
        {
            Log.Warning("Skipping video: yt-dlp returned no metadata for {URL}", url);
            return (string.Empty, "SkipReasonNoMetadata");
        }
        var data = JsonSerializer.Deserialize(rawData, VideoIdJsonContext.Default.YtdlpVideoInfo);
        if (data?.Id is null || data.Duration is null)
        {
            Log.Warning("Skipping video: could not parse video ID or duration for {URL}", url);
            return (string.Empty, "SkipReasonParseFailed");
        }

        DatabaseManager.AddVideoInfoCache(new VideoInfoCache
        {
            Id = data.Id,
            Title = data.Name,
            Author = data.Author,
            Duration = data.Duration,
            Type = UrlType.YouTube
        });

        if (data.IsLive == true)
        {
            Log.Warning("Skipping video: video is a live stream");
            return (string.Empty, "SkipReasonLiveStream");
        }
        var evalResult = Services.RuleEngine.EvaluateUrl(url);
        int maxDurationMinutes = evalResult.MaxDurationMinutes ?? 120;

        if (data.Duration > maxDurationMinutes * 60)
        {
            Log.Warning("Skipping video: duration exceeds allowed duration ({VideoMin:F1}min > {MaxMin}min)", data.Duration / 60.0, maxDurationMinutes);
            return (string.Empty, string.Format("SkipReasonTooLong|{0:F0}|{1}", data.Duration / 60.0, maxDurationMinutes));
        }

        return (data.Id, null);
    }

    public static async Task<string> GetURLResonite(string url)
    {
        var args = new List<string>();
        if (!string.IsNullOrEmpty(ConfigManager.Config.YtdlpDubLanguage))
        {
            args.Add("-f");
            args.Add($"[language={ConfigManager.Config.YtdlpDubLanguage}]");
        }
        args.Add("--flat-playlist");
        args.Add("-i");
        args.Add("-J"); // --dump-single-json
        args.Add("-s");
        args.Add("--impersonate");
        args.Add("safari");
        args.Add("--extractor-args");
        args.Add("youtube:player_client=web");

        var (output, error, exitCode) = await RunYtdlpAsync(args, url);
        if (exitCode != 0)
        {
            if (error.Contains("Sign in to confirm you’re not a bot")) // Exact Text, do not modify.
                Log.Error("Fix this error by running cookie setup.");

            return string.Empty;
        }

        return output;
    }

    /// <summary>
    /// Runs yt-dlp the way ChilloutVR asked, on <paramref name="url"/>: ChilloutVR reads what
    /// its own arguments make yt-dlp print (the JSON, or the downloaded file's path), so those
    /// arguments are kept as they are, minus the game's URL (<paramref name="gameUrl"/>; ours
    /// is appended) and the game's tool paths (ours are added). A download goes to the folder
    /// the game named, mapped to this machine, and the paths yt-dlp prints are mapped back.
    /// DownloadedFile is that file on this machine, when yt-dlp reported one.
    /// </summary>
    public static async Task<(string Output, string Error, int ExitCode, string? DownloadedFile)> RunForChilloutVrAsync(
        IReadOnlyList<string> gameArgs, string gameUrl, string url, ChilloutVrDownload? download)
    {
        var (output, error, exitCode) = await RunYtdlpAsync(BuildChilloutVrArgs(gameArgs, gameUrl, download?.HostPath), url);
        if (download == null)
            return (output, error, exitCode, null);
        var downloadedFile = FindDownloadedFile(output);
        if (download.HostPath != download.GamePath)
            output = output.Replace(download.HostPath, download.GamePath, StringComparison.Ordinal);
        return (output, error, exitCode, downloadedFile);
    }

    // The two lines ChilloutVR reads a download's file from, as its own regexes match them.
    private static readonly Regex MergedFileLine = new(@"\[Merger\] Merging formats into ""(?<file>.*?)""", RegexOptions.Compiled);
    private static readonly Regex ExistingFileLine = new(@"\[download\] (?<file>.*?) has already been downloaded", RegexOptions.Compiled);

    /// <summary>The file yt-dlp reports a download ended in, or null.</summary>
    public static string? FindDownloadedFile(string output)
    {
        var match = MergedFileLine.Match(output);
        if (!match.Success)
            match = ExistingFileLine.Match(output);
        return match.Success ? match.Groups["file"].Value : null;
    }

    /// <summary>The folder a ChilloutVR download goes to: as the game named it, and on this machine.</summary>
    public sealed record ChilloutVrDownload(string GamePath, string HostPath)
    {
        /// <summary>
        /// The line yt-dlp prints for a file that is already in place, which ChilloutVR reads
        /// the file's path from.
        /// </summary>
        public string AlreadyDownloadedLine(string fileName) =>
            $"[download] {GamePath.TrimEnd('\\', '/')}\\{fileName} has already been downloaded";
    }

    // yt-dlp options that only describe the video; ChilloutVR resolves with --dump-json.
    private static readonly HashSet<string> DescribeOptions =
        ["-j", "--dump-json", "-J", "--dump-single-json", "-g", "--get-url", "-s", "--simulate"];

    /// <summary>
    /// The download folder (-P) of a ChilloutVR request that downloads the video rather than
    /// describing it. Null for a request that describes it.
    /// </summary>
    public static string? GetChilloutVrDownloadPath(IReadOnlyList<string> gameArgs)
    {
        if (gameArgs.Any(DescribeOptions.Contains))
            return null;
        for (var i = 0; i < gameArgs.Count - 1; i++)
        {
            if (gameArgs[i] is "-P" or "--paths")
                return gameArgs[i + 1];
        }
        return null;
    }

    /// <summary>
    /// Fills in what yt-dlp's generic JSON for a cached file's local URL lacks: the video's
    /// title, uploader and duration as recorded when it was played, and the file's own size and
    /// duration. The local URL and everything else yt-dlp produced are left as they are. JSON
    /// that cannot be read is returned unchanged.
    /// </summary>
    public static string EnrichCachedVideoJson(string json, string? title, string? uploader,
        double? recordedDuration, MediaProbe.MediaInfo? file)
    {
        System.Text.Json.Nodes.JsonObject node;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject parsed)
                return json;
            node = parsed;
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }

        if (!string.IsNullOrEmpty(title)) node["title"] = title;
        if (!string.IsNullOrEmpty(uploader)) node["uploader"] = uploader;
        // The file's own duration is what will play; the recorded one is the fallback.
        if ((file?.Duration ?? recordedDuration) is { } duration) node["duration"] = duration;
        if (file?.Width is { } width) node["width"] = width;
        if (file?.Height is { } height) node["height"] = height;
        node["is_live"] = false;
        return node.ToJsonString();
    }

    // The ChilloutVR options passed on to yt-dlp. Anything else is dropped: the arguments
    // reach the API from any local caller, and yt-dlp has options such as --exec that run
    // commands. Options taking a value, then flags.
    private static readonly HashSet<string> ChilloutVrValueOptions =
    [
        "-f", "--format", "-S", "--format-sort", "--merge-output-format", "-P", "--paths", "-o", "--output",
        "--impersonate", "--extractor-args", "--referer", "--user-agent",
    ];
    private static readonly HashSet<string> ChilloutVrFlags =
    [
        "-j", "--dump-json", "-J", "--dump-single-json", "-g", "--get-url", "-s", "--simulate", "--skip-download",
        "--ignore-no-formats-error", "--no-playlist", "--restrict-filenames", "--force-overwrites",
    ];
    // The game's own tools: under Proton they are Windows paths, and ours are added anyway.
    private static readonly HashSet<string> GameToolOptions = ["--js-runtimes", "--ffmpeg-location"];

    /// <summary>
    /// ChilloutVR's yt-dlp arguments that are safe to pass on, minus its URL and tool paths.
    /// With <paramref name="hostDownloadPath"/>, the download folder (-P) is replaced by it.
    /// </summary>
    public static List<string> BuildChilloutVrArgs(IReadOnlyList<string> gameArgs, string gameUrl,
        string? hostDownloadPath = null)
    {
        var args = new List<string>();
        List<string>? dropped = null;
        for (var i = 0; i < gameArgs.Count; i++)
        {
            var arg = gameArgs[i];
            var eq = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=') : -1;
            var name = eq > 0 ? arg[..eq] : arg;
            var hasValue = eq < 0 && i + 1 < gameArgs.Count;

            if (ChilloutVrValueOptions.Contains(name))
            {
                if (eq < 0 && !hasValue)
                    continue; // a dangling option at the end
                var value = eq > 0 ? arg[(eq + 1)..] : gameArgs[++i];
                if (hostDownloadPath != null && name is "-P" or "--paths")
                    value = hostDownloadPath;
                args.Add(name);
                args.Add(value);
            }
            else if (ChilloutVrFlags.Contains(arg))
            {
                args.Add(arg);
            }
            else if (GameToolOptions.Contains(name))
            {
                if (eq < 0)
                    i++; // and its value
            }
            else if (arg != "--" && arg != gameUrl)
            {
                // An unknown option, or a value of one: a bare word is never a valid argument
                // here, since the URL is ours to append.
                (dropped ??= []).Add(arg);
            }
        }
        if (dropped != null)
            Log.Warning("Dropped ChilloutVR yt-dlp arguments: {Args}", string.Join(' ', dropped));
        // Without its arguments yt-dlp would download the video instead of describing it.
        return args.Count > 0 ? args : ["--dump-json"];
    }

    public static async Task<Tuple<string, bool>> GetUrl(VideoInfo videoInfo, bool avPro)
    {
        // if url contains "results?" then it's a search
        if (videoInfo.VideoUrl.Contains("results?") && videoInfo.UrlType == UrlType.YouTube)
        {
            const string message = "URL is a search query, cannot get video URL.";
            return new Tuple<string, bool>(message, false);
        }

        var url = videoInfo.VideoUrl;
        var uri = ToUri(url);

        // Select the handler from the type recorded on the VideoInfo rather than
        // re-evaluating the rules against its URL. GetVideoInfo has already canonicalised
        // that URL, so a second evaluation is both redundant and able to disagree with the
        // handler that produced this record in the first place.
        var handler = uri != null ? IntegrationRegistry.ResolveByUrlType(videoInfo.UrlType) : null;
        var args = handler?.GetYtdlpArguments(uri!, avPro) ?? [];
        args.Add("--get-url");

        var (output, error, exitCode) = await RunYtdlpAsync(args, url);

        if (exitCode == 0 && !string.IsNullOrEmpty(output)) // success
            return new Tuple<string, bool>(output, true);

        if (error.Contains("Sign in to confirm you’re not a bot")) // Exact Text, do not modify.
            Log.Error("Fix this error by running cookie setup.");

        // Nothing below can help with a deleted, private or members-only video, and each
        // step costs another yt-dlp launch that VRChat waits through.
        if (IsTerminalFailure(error))
        {
            Log.Information("Not retrying {URL}: {Error}", url, error.Trim());
            return new Tuple<string, bool>(error, false);
        }

        if (avPro)
        {
            Log.Warning("AVPro format request failed retrying without AVPro.");
            return await GetUrl(videoInfo, false);
        }

        // Ultimate fallback for videos with restricted DASH/AVPro formats
        Log.Warning("Standard format request failed ({Error}). Retrying with android fallback client...", error.Trim());
        var fallbackArgs = new List<string>
        {
            "--get-url",
            "--extractor-args", "youtube:player_client=android,web",
            "-f", "b[height<=?1080]/bv*+ba/best"
        };
        var (fallbackOutput, fallbackError, fallbackExitCode) = await RunYtdlpAsync(fallbackArgs, url);
        if (fallbackExitCode == 0 && !string.IsNullOrEmpty(fallbackOutput))
        {
            return new Tuple<string, bool>(fallbackOutput, true);
        }

        return new Tuple<string, bool>(!string.IsNullOrEmpty(fallbackError) ? fallbackError : error, false);
    }

    public static bool IsYouTubePlaylist(string url)
    {
        try
        {
            var uri = new Uri(url);
            if (!YouTubeHosts.Contains(uri.Host))
                return false;
            var query = HttpUtility.ParseQueryString(uri.Query);
            var listParam = query.Get("list");
            return !string.IsNullOrEmpty(listParam);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<List<VideoInfo>> GetPlaylistVideoInfos(string url, bool avPro)
    {
        var results = new List<VideoInfo>();
        var args = new List<string>
        {
            "--flat-playlist",
            "-j",
            "--ignore-config",
            "--no-warnings",
            "--encoding", "utf-8"
        };

        if (File.Exists(YtdlManager.FfmpegPath))
        {
            args.Add("--ffmpeg-location");
            args.Add(YtdlManager.FfmpegPath);
        }
        if (File.Exists(YtdlManager.DenoPath))
        {
            args.Add("--js-runtimes");
            args.Add($"deno:{YtdlManager.DenoPath}");
        }
        if (Program.IsCookiesEnabledAndValid())
        {
            args.Add("--cookies");
            args.Add(YtdlManager.CookiesPath);
        }
        args.AddRange(YtdlManager.SplitArguments(ConfigManager.Config.YtdlpAdditionalArgs));
        args.Add("--");
        args.Add(url);

        var (output, error, exitCode) = await ProcessRunner.RunAsync(YtdlManager.YtdlPath, args);

        if (exitCode != 0)
        {
            Log.Error("Failed to get playlist entries: {Error}", error);
            return results;
        }

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var data = JsonSerializer.Deserialize(line.Trim(), VideoIdJsonContext.Default.YtdlpVideoInfo);
                if (data?.Id == null) continue;

                results.Add(new VideoInfo
                {
                    VideoUrl = $"https://www.youtube.com/watch?v={data.Id}",
                    VideoId = data.Id,
                    UrlType = UrlType.YouTube,
                    DownloadFormat = avPro ? DownloadFormat.Webm : DownloadFormat.MP4
                });
            }
            catch (Exception ex)
            {
                Log.Warning("Failed to parse playlist entry: {Error}", ex.Message);
            }
        }

        Log.Information("Extracted {Count} videos from playlist: {URL}", results.Count, url);
        return results;
    }
}