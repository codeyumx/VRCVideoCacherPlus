using System.Globalization;
using System.Text.Json;
using Serilog;
using VRCVideoCacher.YTDL;

namespace VRCVideoCacher.Utils;

public static class MediaProbe
{
    private static readonly ILogger Log = Program.Logger.ForContext(typeof(MediaProbe));

    public readonly record struct MediaInfo(int? Width, int? Height, double? Duration);

    /// <summary>
    /// Reads a video file's size and duration with the ffprobe that ships next to the ffmpeg
    /// in use. Returns null when there is no ffprobe or it cannot read the file.
    /// </summary>
    public static async Task<MediaInfo?> ProbeAsync(string filePath)
    {
        var ffmpegDir = Path.GetDirectoryName(YtdlManager.FfmpegPath);
        if (string.IsNullOrEmpty(ffmpegDir))
            return null;
        var ffprobe = Path.Join(ffmpegDir, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        if (!File.Exists(ffprobe))
            return null;

        try
        {
            var (output, _, exitCode) = await ProcessRunner.RunAsync(ffprobe,
            [
                "-v", "error",
                "-select_streams", "v:0",
                "-show_entries", "stream=width,height:format=duration",
                "-of", "json",
                filePath,
            ]);
            return exitCode == 0 ? Parse(output) : null;
        }
        catch (Exception ex)
        {
            Log.Warning("ffprobe failed on {File}: {Error}", filePath, ex.Message);
            return null;
        }
    }

    // {"streams":[{"width":1920,"height":1080}],"format":{"duration":"212.120000"}}
    public static MediaInfo? Parse(string ffprobeJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(ffprobeJson);
            var root = doc.RootElement;
            int? width = null, height = null;
            if (root.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0)
            {
                var stream = streams[0];
                if (stream.TryGetProperty("width", out var w) && w.TryGetInt32(out var wv)) width = wv;
                if (stream.TryGetProperty("height", out var h) && h.TryGetInt32(out var hv)) height = hv;
            }
            double? duration = null;
            if (root.TryGetProperty("format", out var format) &&
                format.TryGetProperty("duration", out var d) &&
                double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
                duration = dv;
            return new MediaInfo(width, height, duration);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
