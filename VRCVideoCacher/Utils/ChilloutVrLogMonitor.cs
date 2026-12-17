using System.Text;
using System.Text.RegularExpressions;
using Serilog;
using VRCVideoCacher.YTDL;

namespace VRCVideoCacher.Utils;

/// <summary>
/// Follows ChilloutVR's Player.log for its video players, as VrcLogMonitor does for VRChat, so
/// ChilloutVR plays show under Now Playing. Only while Patch ChilloutVR is on.
///
/// ChilloutVR rewrites Player.log at every launch (the old one becomes Player-prev.log). A
/// handle kept open would follow the renamed file, or block the rename, so the file is opened
/// for each read instead, and read from the start again when it is shorter than before.
/// </summary>
public static class ChilloutVrLogMonitor
{
    private static readonly ILogger Log = Program.Logger.ForContext(typeof(ChilloutVrLogMonitor));
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    // ChilloutVR's AVPro lines carry no timestamp. It opens a downloaded file by its path, or a
    // URL when it resolved one with --dump-json.
    private static readonly Regex AvProOpeningRegex = new(
        @"\[AVProVideo\] Opening (?<target>.+?) \(offset", RegexOptions.Compiled);
    private static readonly Regex AvProPlayingRegex = new(
        @"\[AVProVideo\] Using playback path", RegexOptions.Compiled);
    private static readonly Regex AvProErrorRegex = new(
        @"\[AVProVideo\] Error:\s+(?<error>.+)", RegexOptions.Compiled);
    private static readonly Regex AvProShutdownRegex = new(
        @"\[AVProVideo\] Shutdown", RegexOptions.Compiled);
    private static readonly Regex LeftInstanceRegex = new(
        @"Instances\.MarkInstanceAsLeft", RegexOptions.Compiled);

    private static CancellationTokenSource? _cts;
    private static Task? _monitorTask;

    public static void Start()
    {
        if (_monitorTask != null) return;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(Program.ShutdownToken);
        _monitorTask = Task.Run(() => MonitorLoop(_cts.Token), _cts.Token);
    }

    public static void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { _monitorTask?.Wait(2000); }
        catch (Exception ex) { Log.Debug(ex, "Error stopping ChilloutVR log monitor."); }
        _cts.Dispose();
        _cts = null;
        _monitorTask = null;
    }

    private static async Task MonitorLoop(CancellationToken ct)
    {
        // Joined at the end: what is already in the log belongs to plays we never saw.
        long? position = null;
        var announced = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (ConfigManager.Config.PatchChilloutVr && FileTools.ChilloutVrPlayerLogPath is { } path && File.Exists(path))
                {
                    if (!announced)
                    {
                        Log.Information("Now monitoring ChilloutVR log file: {File}", path);
                        announced = true;
                    }
                    position = ReadNewLines(path, position);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Reading the ChilloutVR log failed.");
            }

            try { await Task.Delay(PollInterval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Parses the complete lines written since <paramref name="position"/> and returns the
    /// position after them. Null starts at the end of the file.
    /// </summary>
    private static long ReadNewLines(string path, long? position)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = fs.Length;
        if (position == null)
            return length;
        // Shorter than what was read: ChilloutVR started a new log.
        var start = length < position.Value ? 0 : position.Value;
        if (length == start)
            return start;

        var buffer = new byte[length - start];
        fs.Seek(start, SeekOrigin.Begin);
        fs.ReadExactly(buffer);
        // Only whole lines; a line still being written is read on the next poll.
        var end = Array.LastIndexOf(buffer, (byte)'\n');
        if (end < 0)
            return start;

        foreach (var line in Encoding.UTF8.GetString(buffer, 0, end).Split('\n'))
            ParseLogLine(line.TrimEnd('\r'));
        return start + end + 1;
    }

    internal static void ParseLogLine(string line)
    {
        var match = AvProOpeningRegex.Match(line);
        if (match.Success)
        {
            OnOpening(match.Groups["target"].Value);
            return;
        }

        if (AvProPlayingRegex.IsMatch(line))
        {
            ActiveStreamTracker.UpdateSessionStatus(string.Empty, "Playing", DateTime.UtcNow);
            return;
        }

        match = AvProErrorRegex.Match(line);
        if (match.Success)
        {
            Log.Warning("ChilloutVR log: AVPro load error: {Error}", match.Groups["error"].Value);
            ActiveStreamTracker.UpdateSessionStatus(string.Empty, "Failed");
            return;
        }

        if (AvProShutdownRegex.IsMatch(line) || LeftInstanceRegex.IsMatch(line))
            ActiveStreamTracker.ClearAllSessions();
    }

    private static void OnOpening(string target)
    {
        var isUrl = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        // A file is known by its name, which is how the API registered it: ChilloutVR writes
        // the same path with different separators.
        var key = isUrl ? target : ActiveStreamTracker.ChilloutVrFileKey(target);
        Log.Information("ChilloutVR log: AVPro opening {Target}", target);

        var session = new ActiveVideoSession
        {
            ResolvedUrl = key,
            StartTime = DateTime.UtcNow,
            Status = "Loading",
            IsLocalStream = isUrl && VrcLogMonitor.IsLocalServerUrl(uri!, target),
        };
        if (ActiveStreamTracker.TryGetUrlInfo(key, out var info))
        {
            session.Title = info.Title;
            session.OriginalUrl = info.OriginalUrl;
            session.VideoId = info.VideoId;
            session.Duration = info.Duration;
        }
        else
        {
            session.Title = isUrl ? target : Path.GetFileName(target.Replace('\\', '/'));
            session.OriginalUrl = key;
        }
        ActiveStreamTracker.AddOrUpdateSession(session);
    }
}
