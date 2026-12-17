using System.Net.Http.Headers;
using System.Net.Sockets;

namespace yt_dlp;

internal static class Program
{
    private static string _logFilePath = string.Empty;
    private const string BaseUrl = "http://127.0.0.1:9696";

    private static void WriteLog(string message)
    {
        try
        {
            using var sw = new StreamWriter(_logFilePath, true);
            sw.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}");
        }
        catch (Exception)
        {
            // ignore
        }
    }

    public static async Task Main(string[] args)
    {
        // The stub sits where the game keeps its yt-dlp, so the folder it runs from names the
        // game, and the log goes next to it.
        var appDataPath = AppContext.BaseDirectory;
        _logFilePath = Path.Join(appDataPath, "ytdl.log");

        // ChilloutVR reads yt-dlp's JSON, so the cacher runs yt-dlp with ChilloutVR's own
        // arguments and needs them passed along.
        var isChilloutVr = appDataPath.Contains("ChilloutVR", StringComparison.OrdinalIgnoreCase);
        var url = string.Empty;
        var avPro = !isChilloutVr;
        string source = isChilloutVr ? "chilloutvr" : "vrchat";
        foreach (var arg in args)
        {
            if (isChilloutVr)
            {
                if (arg.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    url = arg;
                    break;
                }
                continue;
            }

            if (arg.Contains("[protocol^=http]"))
            {
                avPro = false;
                continue;
            }

            // --flat-playlist -i -J -s --no-playlist
            if (arg.Contains("--flat-playlist"))
            {
                source = "resonite";
                continue;
            }

            if (!arg.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                continue;

            url = arg;
            break;
        }

        WriteLog($"Starting with args: {string.Join(" ", args)}, avPro: {avPro}, source: {source}");

        if (string.IsNullOrEmpty(url))
        {
            WriteLog("[Error] No URL found in arguments");
            await Console.Error.WriteLineAsync("ERROR: [VRCVideoCacher] No URL found in arguments");
            Environment.ExitCode = 1;
            return;
        }

        try
        {
            // A ChilloutVR download runs yt-dlp to completion before the reply, which for a long
            // video takes longer than HttpClient's default 100 seconds.
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VRCVideoCacher", "1.0"));
            var inputUrl = Uri.EscapeDataString(url);
            var requestUrl = $"{BaseUrl}/api/getvideo?url={inputUrl}&avpro={avPro}&source={source}";
            if (isChilloutVr)
                requestUrl += $"&args={Uri.EscapeDataString(string.Join('\n', args))}";
            var response = await httpClient.GetAsync(requestUrl);
            var output = await response.Content.ReadAsStringAsync();
            WriteLog($"[Response] {output}");
            if (!response.IsSuccessStatusCode)
                throw new Exception(output);
            Console.WriteLine(output);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException socketEx && socketEx.SocketErrorCode == SocketError.ConnectionRefused)
        {
            WriteLog("[Error] Connection refused. Is the server running?");
            await Console.Error.WriteLineAsync("ERROR: [VRCVideoCacher] Connection refused. Is VRCVideoCacher running?");
            // The stub's own file: yt-dlp.exe for VRChat and Resonite, youtube-dl.exe for ChilloutVR.
            var ytdlPath = Environment.ProcessPath ?? Path.Join(appDataPath, "yt-dlp.exe");
            if (File.Exists(ytdlPath) && File.GetAttributes(ytdlPath).HasFlag(FileAttributes.ReadOnly))
            {
                var attr = File.GetAttributes(ytdlPath);
                attr &= ~FileAttributes.ReadOnly;
                File.SetAttributes(ytdlPath, attr);
            }
            Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            WriteLog($"[Error] {ex}");
            await Console.Error.WriteLineAsync($"ERROR: [VRCVideoCacher] {ex.GetType().Name}: {ex.Message}");
            Environment.ExitCode = 1;
        }
    }
}