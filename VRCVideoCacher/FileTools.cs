using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.Versioning;
using Serilog;
using ValveKeyValue;

namespace VRCVideoCacher;

public class FileTools
{
    private static readonly ILogger Log = Program.Logger.ForContext<FileTools>();
    public static readonly string? YtdlPathVrc;
    private static readonly string? BackupPathVrc;
    private static readonly string? YtdlPathReso;
    private static readonly string? BackupPathReso;
    // ChilloutVR keeps yt-dlp in its game data folder, inside the Steam install (also under
    // Proton). Looked up on first use so nobody without ChilloutVR patching pays for it.
    private static readonly Lazy<string?> DefaultYtdlPathCvr = new(() =>
        GetSteamLibraryPaths("661130")
            .Select(library => Path.Join(library, "steamapps/common/ChilloutVR/ChilloutVR_Data"))
            .Where(Directory.Exists)
            .Select(dataPath => Path.Join(dataPath, "yt-dlp.exe"))
            .FirstOrDefault());
    // ChilloutVR's yt-dlp: the location set in Settings, else the default one. Read live so a
    // changed location applies on save.
    private static string? YtdlPathCvr => string.IsNullOrEmpty(ConfigManager.Config.ChilloutVrYtdlpPath)
        ? DefaultYtdlPathCvr.Value
        : ConfigManager.Config.ChilloutVrYtdlpPath;
    private static string? BackupPathCvr => YtdlPathCvr is { } path ? $"{path}.bkp" : null;
    private static readonly ImmutableList<string> SteamPaths = [".var/app/com.valvesoftware.Steam", ".steam/steam", ".local/share/Steam"];

    static FileTools()
    {
        string resoPath;
        if (!string.IsNullOrEmpty(ConfigManager.Config.ResonitePath))
        {
            resoPath = ConfigManager.Config.ResonitePath;
        }
        else
        {
            var path = GetResonitePath();
            if (string.IsNullOrEmpty(path))
            {
                Log.Warning("Unable to find Resonite path at: {path}, Resonite patching will be unavailable.", path);
                resoPath = string.Empty;
            }
            else
            {
                resoPath = $@"{path}\steamapps\common\Resonite";
            }
        }
        if (!string.IsNullOrEmpty(resoPath))
        {
            YtdlPathReso = $@"{resoPath}\RuntimeData\yt-dlp.exe";
            BackupPathReso = $"{YtdlPathReso}.bkp";
        }

        var localLowPath = GetLocalLowPath("438100");
        if (localLowPath == null)
        {
            Log.Warning("Unable to find VRChat compat data, VRChat yt-dlp patching will be unavailable.");
        }
        else
        {
            var vrcPath = Path.Join(localLowPath, "VRChat/VRChat/Tools/yt-dlp.exe");
            if (!File.Exists(vrcPath))
            {
                Log.Warning("YT-DLP not found at expected VRChat path: {Path}", vrcPath);
            }
            else
            {
                YtdlPathVrc = vrcPath;
                BackupPathVrc = $"{vrcPath}.bkp";
            }
        }
    }

    /// <summary>
    /// A Windows game's AppData\LocalLow: the user's own on Windows, the game's Proton
    /// prefix on Linux. Null when the prefix is not found.
    /// </summary>
    private static string? GetLocalLowPath(string steamAppId)
    {
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "Low";
        if (!OperatingSystem.IsLinux())
            throw new NotImplementedException("Unknown platform");

        var compatPath = GetCompatPath(steamAppId);
        return string.IsNullOrEmpty(compatPath)
            ? null
            : Path.Join(compatPath, "pfx/drive_c/users/steamuser/AppData/LocalLow");
    }

    private static string? GetResonitePath()
    {
        const string appid = "2519830";
        if (!OperatingSystem.IsWindows())
        {
            Log.Warning("GetResonitePath is currently only supported on Windows");
            return null;
        }
        const string libraryFolders = @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf";
        if (!Path.Exists(libraryFolders))
        {
            Log.Warning("GetResonitePath: Steam libraryfolders.vdf not found at expected location: {Path}", libraryFolders);
            return null;
        }

        try
        {
            var stream = File.OpenRead(libraryFolders);
            KVObject data = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
            foreach (var folder in data)
            {
                var apps = (IEnumerable<KVObject>)folder["apps"];
                if (apps.Any(app => app.Name == appid))
                {
                    return folder["path"].ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning("GetResonitePath: Exception while reading libraryfolders.vdf: {Error}", e.Message);
        }

        return null;
    }

    [SupportedOSPlatform("linux")]
    private static string? GetCompatPath(string appid)
    {
        if (!OperatingSystem.IsLinux())
            throw new InvalidOperationException("GetCompatPath is only supported on Linux");

        return GetSteamLibraryPaths(appid)
            .Select(path => Path.Join(path, $"steamapps/compatdata/{appid}"))
            .FirstOrDefault(Path.Exists);
    }

    /// <summary>
    /// The Steam library folders that hold <paramref name="appid"/>, read from Steam's
    /// libraryfolders.vdf: the default Steam install on Windows, the usual Steam locations
    /// (native and Flatpak) on Linux.
    /// </summary>
    private static List<string> GetSteamLibraryPaths(string appid)
    {
        List<string> vdfPaths;
        if (OperatingSystem.IsWindows())
        {
            vdfPaths = [@"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf"];
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            vdfPaths = SteamPaths
                .Select(path => Path.Join(home, path, "steamapps/libraryfolders.vdf"))
                .ToList();
        }
        vdfPaths = vdfPaths.Where(File.Exists).ToList();

        if (vdfPaths.Count == 0)
        {
            Log.Error("No Steam folder exists!");
            return [];
        }

        List<string> libraryPaths = [];
        foreach (var libraryFolders in vdfPaths)
        {
            Log.Debug("Checking Steam libraryfolders.vdf at {Path}", libraryFolders);
            try
            {
                using var stream = File.OpenRead(libraryFolders);
                KVObject data = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
                foreach (var folder in data)
                {
                    // See https://github.com/ValveResourceFormat/ValveKeyValue/issues/30#issuecomment-1581924891
                    var apps = (IEnumerable<KVObject>)folder["apps"];
                    if (apps.Any(app => app.Name == appid))
                        libraryPaths.Add(folder["path"].ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (Exception e)
            {
                Log.Warning("Could not read {Path}: {Error}", libraryFolders, e.Message);
            }
        }
        return libraryPaths;
    }

    // Every yt-dlp-stub build carries this message (as a UTF-16 string literal), so a stub left
    // behind by an older build is recognised even though its hash differs from today's stub.
    private static readonly byte[] StubMarker = System.Text.Encoding.Unicode.GetBytes("[VRCVideoCacher]");

    /// <summary>
    /// Whether <paramref name="content"/> is a yt-dlp-stub, this build's or an older one, as
    /// opposed to the game's own yt-dlp.
    /// </summary>
    public static bool IsYtdlpStub(byte[] content) => content.AsSpan().IndexOf(StubMarker) >= 0;

    public static string? LocateFile(string filename)
    {
        var systemPath = Environment.GetEnvironmentVariable("PATH");
        if (systemPath == null) return null;

        var systemPaths = systemPath.Split(Path.PathSeparator);

        var paths = systemPaths
            .Select(path => Path.Join(path, filename))
            .Where(Path.Exists)
            .ToImmutableList();
        return paths.Count > 0 ? paths.First() : null;
    }

    public static void MarkFileExecutable(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"File not found: {path}");

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            mode |= UnixFileMode.UserExecute;
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>
    /// Brings the on-disk yt-dlp stubs in line with the current PatchVrChat and
    /// PatchResonite settings: patches what is enabled, restores what is not.
    ///
    /// Replaces a patch-only pass that never undid anything, so turning a toggle off left
    /// the game patched until the user happened to quit the application cleanly — and let
    /// the Settings screen apply the change immediately rather than deferring it to the
    /// next launch with no indication that it had.
    /// </summary>
    public static void ApplyPatchSettings()
    {
        if (ConfigManager.Config.PatchVrChat)
        {
            if (!BackupAndReplaceYtdl(YtdlPathVrc, BackupPathVrc))
                Log.Warning("Can't find VRC data, it may not be installed. {Path}", YtdlPathVrc);
        }
        else
        {
            RestoreYtdl(YtdlPathVrc, BackupPathVrc);
        }

        if (ConfigManager.Config.PatchResonite)
        {
            if (!BackupAndReplaceYtdl(YtdlPathReso, BackupPathReso))
                Log.Warning("Can't find Resonite data, it may not be installed. {Path}", YtdlPathReso);
        }
        else
        {
            RestoreYtdl(YtdlPathReso, BackupPathReso);
        }

        if (ConfigManager.Config.PatchChilloutVr)
        {
            if (!BackupAndReplaceYtdl(YtdlPathCvr, BackupPathCvr))
                Log.Warning("Can't find ChilloutVR data, it may not be installed. {Path}", YtdlPathCvr);
        }
        else
        {
            RestoreChilloutVr();
        }
    }

    public static void RestoreAllYtdl()
    {
        RestoreYtdl(YtdlPathVrc, BackupPathVrc);
        RestoreYtdl(YtdlPathReso, BackupPathReso);
        RestoreChilloutVr();
    }

    /// <summary>
    /// Restores ChilloutVR's yt-dlp at the location currently configured. Settings calls this
    /// before switching locations, so the old one is not left patched.
    /// </summary>
    public static void RestoreChilloutVr() => RestoreYtdl(YtdlPathCvr, BackupPathCvr);

    private static bool BackupAndReplaceYtdl(string? ytdlPath, string? backupPath)
    {
        if (string.IsNullOrEmpty(ytdlPath) ||
            string.IsNullOrEmpty(backupPath) ||
            !Directory.Exists(Path.GetDirectoryName(ytdlPath)))
        {
            return false;
        }

        try
        {
            var existing = File.Exists(ytdlPath) ? File.ReadAllBytes(ytdlPath) : null;
            if (existing != null && Program.ComputeBinaryContentHash(existing) == Program.YtdlpHash)
            {
                Log.Information("YT-DLP is already patched.");
                return true;
            }
            // A stub from an older build (left behind by a crash) is replaced in place: backing
            // it up would overwrite the game's real yt-dlp in the backup with a stub.
            if (existing != null && IsYtdlpStub(existing))
            {
                Log.Information("Replacing a yt-dlp-stub from an older build.");
                File.SetAttributes(ytdlPath, FileAttributes.Normal);
                File.Delete(ytdlPath);
            }
            else if (existing != null)
            {
                if (File.Exists(backupPath))
                {
                    try
                    {
                        File.SetAttributes(backupPath, FileAttributes.Normal);
                        File.Delete(backupPath);
                    }
                    catch
                    {
                        // ignore permission issue on backup
                    }
                }
                File.Move(ytdlPath, backupPath);
                Log.Information("Backed up YT-DLP.");
            }
            using var stream = Program.GetYtDlpStub();
            using var fileStream = File.Create(ytdlPath);
            stream.CopyTo(fileStream);
            fileStream.Close();
            try
            {
                var attr = File.GetAttributes(ytdlPath);
                attr |= FileAttributes.ReadOnly;
                File.SetAttributes(ytdlPath, attr);
            }
            catch
            {
                // ignore attribute set failure on locked files
            }
            Log.Information("Patched YT-DLP.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unable to patch YT-DLP at {Path} (file or directory may be read-only/locked)", ytdlPath);
            return false;
        }
    }

    private static void RestoreYtdl(string? ytdlPath, string? backupPath)
    {
        if (string.IsNullOrEmpty(ytdlPath) ||
            string.IsNullOrEmpty(backupPath) ||
            !File.Exists(backupPath))
            return;

        try
        {
            Log.Information("Restoring yt-dlp...");
            if (File.Exists(ytdlPath))
            {
                File.SetAttributes(ytdlPath, FileAttributes.Normal);
                File.Delete(ytdlPath);
            }
            File.Move(backupPath, ytdlPath);
            var attr = File.GetAttributes(ytdlPath);
            attr &= ~FileAttributes.ReadOnly;
            File.SetAttributes(ytdlPath, attr);
            Log.Information("Restored YT-DLP.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to restore yt-dlp at {Path}", ytdlPath);
        }
    }
}