using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.Versioning;
using Serilog;
using ValveKeyValue;
using VRCVideoCacher.Utils;

namespace VRCVideoCacher;

public class FileTools
{
    private static readonly ILogger Log = Program.Logger.ForContext<FileTools>();
    public static readonly string? YtdlPathVrc;
    private static readonly string? BackupPathVrc;
    private static readonly string? YtdlPathReso;
    private static readonly string? BackupPathReso;
    private const string ChilloutVrAppId = "661130";
    // ChilloutVR keeps yt-dlp in its game data folder, inside the Steam install (also under
    // Proton), named youtube-dl.exe: that is the only name the game runs. Looked up on first
    // use so nobody without ChilloutVR patching pays for it.
    private static readonly Lazy<string?> DefaultYtdlPathCvr = new(() =>
        GetSteamLibraryPaths(ChilloutVrAppId)
            .Select(library => Path.Join(library, "steamapps/common/ChilloutVR/ChilloutVR_Data"))
            .Where(Directory.Exists)
            .Select(dataPath => Path.Join(dataPath, "youtube-dl.exe"))
            .FirstOrDefault());
    // Builds up to 2026.12.16-rc2 put the ChilloutVR stub at yt-dlp.exe, which the game never runs.
    private const string LegacyStubNameCvr = "yt-dlp.exe";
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
    /// The path on this machine for a path ChilloutVR (a Windows program) passed to yt-dlp.
    /// On Windows that is the path itself. Under Proton, Z: is the Linux root and C: the
    /// game's prefix. Null for a path that cannot be mapped.
    /// </summary>
    public static string? ToChilloutVrHostPath(string gamePath)
    {
        if (OperatingSystem.IsWindows())
            return gamePath;
        return MapProtonPath(gamePath, () => OperatingSystem.IsLinux() ? GetCompatPath(ChilloutVrAppId) : null);
    }

    /// <summary>
    /// Maps a Windows path from inside a Proton prefix to the Linux path: Z: is the Linux
    /// root, C: is the prefix's drive_c under <paramref name="compatPath"/>. Null for any
    /// other drive, a relative path, or C: without a prefix.
    /// </summary>
    internal static string? MapProtonPath(string gamePath, Func<string?> compatPath)
    {
        if (gamePath.Length < 3 || gamePath[1] != ':' || gamePath[2] is not ('\\' or '/'))
            return null;

        var rest = gamePath[3..].Replace('\\', '/');
        switch (char.ToUpperInvariant(gamePath[0]))
        {
            case 'Z':
                return "/" + rest;
            case 'C':
                var prefix = compatPath();
                return string.IsNullOrEmpty(prefix) ? null : $"{prefix.TrimEnd('/')}/pfx/drive_c/{rest}";
            default:
                return null;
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

        lock (CvrLock)
        {
            RemoveLegacyChilloutVrStub();
            if (ConfigManager.Config.PatchChilloutVr)
            {
                if (!BackupAndReplaceYtdl(YtdlPathCvr, BackupPathCvr))
                    Log.Warning("Can't find ChilloutVR data, it may not be installed. {Path}", YtdlPathCvr);
                WatchChilloutVr(YtdlPathCvr);
            }
            else
            {
                WatchChilloutVr(null);
                RestoreYtdl(YtdlPathCvr, BackupPathCvr);
            }
        }
    }

    // ChilloutVR downloads its yt-dlp again when it decides there is an update, which can
    // replace the stub while the application runs. The watcher patches the new one in turn.
    private static readonly object CvrLock = new();
    private static FileSystemWatcher? _cvrWatcher;
    private static Timer? _cvrRepatchTimer;
    private static int _cvrRepatchAttempts;
    private const int CvrRepatchDelayMs = 3000;
    private const int CvrRepatchMaxAttempts = 5;

    /// <summary>
    /// Watches <paramref name="ytdlPath"/> for the game replacing it; null stops watching.
    /// Called under <see cref="CvrLock"/>.
    /// </summary>
    private static void WatchChilloutVr(string? ytdlPath)
    {
        _cvrWatcher?.Dispose();
        _cvrWatcher = null;
        if (string.IsNullOrEmpty(ytdlPath) || Path.GetDirectoryName(ytdlPath) is not { } dir || !Directory.Exists(dir))
            return;

        try
        {
            var watcher = new FileSystemWatcher(dir, Path.GetFileName(ytdlPath))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, _) => ScheduleChilloutVrRepatch(resetAttempts: true);
            watcher.Changed += (_, _) => ScheduleChilloutVrRepatch(resetAttempts: true);
            watcher.Renamed += (_, _) => ScheduleChilloutVrRepatch(resetAttempts: true);
            watcher.EnableRaisingEvents = true;
            _cvrWatcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Warning("Cannot watch {Path} for ChilloutVR updates: {Error}", ytdlPath, ex.Message);
        }
    }

    // A download raises several events, and the game may still be writing the file: wait for
    // quiet, then patch, and retry a locked file a few times.
    private static void ScheduleChilloutVrRepatch(bool resetAttempts)
    {
        lock (CvrLock)
        {
            if (resetAttempts)
                _cvrRepatchAttempts = 0;
            _cvrRepatchTimer ??= new Timer(_ => RepatchChilloutVr());
            _cvrRepatchTimer.Change(CvrRepatchDelayMs, Timeout.Infinite);
        }
    }

    private static void RepatchChilloutVr()
    {
        lock (CvrLock)
        {
            if (_cvrWatcher == null || !ConfigManager.Config.PatchChilloutVr || YtdlPathCvr is not { } path)
                return;
            try
            {
                // Our own write raises the same events: the stub is left as it is.
                if (!File.Exists(path) || YtdlpStub.IsStub(File.ReadAllBytes(path)))
                    return;
            }
            catch (IOException)
            {
                // Still being written: fall through to the retry below.
            }

            Log.Information("ChilloutVR replaced its yt-dlp; patching it again.");
            if (BackupAndReplaceYtdl(path, BackupPathCvr))
                return;
            if (++_cvrRepatchAttempts < CvrRepatchMaxAttempts)
                _cvrRepatchTimer?.Change(CvrRepatchDelayMs, Timeout.Infinite);
            else
                Log.Warning("Gave up patching ChilloutVR's yt-dlp at {Path} again; it is patched on the next start.", path);
        }
    }

    /// <summary>
    /// Deletes the stub older builds left at ChilloutVR_Data\yt-dlp.exe. Only a file that
    /// carries the stub's marker is deleted: anything else there is the game's own.
    /// </summary>
    private static void RemoveLegacyChilloutVrStub()
    {
        if (Path.GetDirectoryName(DefaultYtdlPathCvr.Value) is not { } dataPath)
            return;
        var legacyPath = Path.Join(dataPath, LegacyStubNameCvr);
        // The user may have pointed the ChilloutVR location at this very file.
        if (string.Equals(Path.GetFullPath(legacyPath), YtdlPathCvr is { } cvr ? Path.GetFullPath(cvr) : null,
                StringComparison.OrdinalIgnoreCase))
            return;
        DeleteIfStub(legacyPath);
    }

    /// <summary>
    /// Deletes <paramref name="path"/> if it is a yt-dlp-stub, i.e. a file this application
    /// wrote. Any other file is left alone.
    /// </summary>
    private static void DeleteIfStub(string path)
    {
        try
        {
            if (!File.Exists(path) || !YtdlpStub.IsStub(File.ReadAllBytes(path)))
                return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            Log.Information("Removed yt-dlp-stub at {Path}.", path);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to remove yt-dlp-stub at {Path}", path);
        }
    }

    public static void RestoreAllYtdl()
    {
        RestoreYtdl(YtdlPathVrc, BackupPathVrc);
        RestoreYtdl(YtdlPathReso, BackupPathReso);
        RestoreChilloutVr();
    }

    /// <summary>
    /// Restores ChilloutVR's yt-dlp at the location currently configured, and stops patching
    /// it again. Settings calls this before switching locations, so the old one is not left
    /// patched; ApplyPatchSettings then watches the new one.
    /// </summary>
    public static void RestoreChilloutVr()
    {
        lock (CvrLock)
        {
            WatchChilloutVr(null);
            RestoreYtdl(YtdlPathCvr, BackupPathCvr);
        }
    }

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
            if (existing != null && YtdlpStub.IsStub(existing))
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
        if (string.IsNullOrEmpty(ytdlPath) || string.IsNullOrEmpty(backupPath))
            return;
        // No backup: the game had no yt-dlp there when it was patched. Only the stub is
        // removed, so the game downloads its own again.
        if (!File.Exists(backupPath))
        {
            DeleteIfStub(ytdlPath);
            return;
        }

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