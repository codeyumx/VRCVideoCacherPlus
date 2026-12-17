using System.Globalization;
using System.Linq;
using Jeek.Avalonia.Localization;
using Serilog;
using VRCVideoCacher.Models;
using VRCVideoCacher.Utils;

// ReSharper disable FieldCanBeMadeReadOnly.Global

namespace VRCVideoCacher;

public class ConfigManager
{
    public static ConfigModel Config { get; private set; }
    private static readonly ILogger Log = Program.Logger.ForContext<ConfigManager>();
    private static readonly string ConfigFilePath;

    // Events for UI
    public static event Action? OnConfigChanged;

    static ConfigManager()
    {
        Log.Information("Loading config...");
        ConfigFilePath = Path.Join(Program.DataPath, "Config.json");
        Log.Debug("Using config file path: {ConfigFilePath}", ConfigFilePath);

        ConfigModel? newConfig = null;
        try
        {
            if (File.Exists(ConfigFilePath))
                newConfig = Json.Deserialize<ConfigModel>(File.ReadAllText(ConfigFilePath));
            if (newConfig != null)
                Config = newConfig;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load config, creating new one...");
        }

        if (Config == null)
        {
            Log.Information("No valid config found, creating new one...");
            Config = new ConfigModel
            {
                Language = GetSystemLanguage()
            };
            if (!LaunchArgs.HasGui)
                FirstRunConsole();
        }
        else
        {
            Log.Information("Config loaded successfully.");
        }

        if (Config.YtdlpWebServerUrl.EndsWith('/'))
            Config.YtdlpWebServerUrl = Config.YtdlpWebServerUrl.TrimEnd('/');

        // Repairs and seeds the rule list. Called with the instance rather than reaching
        // for ConfigManager.Config: PlusConfigManager has no static state of its own, so
        // there is no initialiser to re-enter here.
        var plusConfigCarriedOver = PlusConfigManager.Initialize(Config);

        Log.Information("Loaded config.");
        TrySaveConfig();

        // Only once the carried-over values are safely in Config.json: TrySaveConfig throws
        // if the write fails, which leaves PlusConfig.json in place to be read again next launch.
        if (plusConfigCarriedOver)
            PlusConfigManager.RetirePlusConfigFile();
    }

    public static void TrySaveConfig()
    {
        var newConfig = Json.Serialize(Config);
        var oldConfig = File.Exists(ConfigFilePath) ? File.ReadAllText(ConfigFilePath) : string.Empty;
        if (newConfig == oldConfig)
            return;

        Log.Information("Config changed, saving...");
        AtomicFile.WriteAllText(ConfigFilePath, newConfig);
        Log.Information("Config saved.");

        OnConfigChanged?.Invoke();
    }

    public static void SetVideoPlayersEnabled(bool enabled)
    {
        Config.VideoPlayersEnabled = enabled;

        var rule = Config.UriRules.FirstOrDefault(r => r.Name == "Block all Videos");
        if (!enabled)
        {
            if (rule == null)
            {
                rule = new UriRule
                {
                    Name = "Block all Videos",
                    Pattern = ".*",
                    Action = RuleAction.Block,
                    Enabled = true
                };
                Config.UriRules.Insert(0, rule);
            }
            else
            {
                rule.Enabled = true;
                Config.UriRules.Remove(rule);
                Config.UriRules.Insert(0, rule);
            }
        }
        else
        {
            if (rule != null)
            {
                rule.Enabled = false;
            }
        }

        TrySaveConfig();

        if (!enabled)
        {
            // Fire-and-forget: severing spawns subprocesses and must not block whoever
            // toggled the setting. Outcome is reported through the log.
            // No elevation here: this fires from a settings toggle, and a polkit/UAC
            // dialog nobody asked for is worse than a connection that keeps playing.
            _ = Utils.ConnectionSevering.SeverAllAsync();
        }
    }

    private static bool GetUserConfirmation(string prompt, bool defaultValue)
    {
        var defaultOption = defaultValue ? "Y/n" : "y/N";
        var message = $"{prompt} ({defaultOption}):";
        message = message.TrimStart();
        Log.Information("{UserConfirmationMessage}", message);
        var input = Console.ReadLine();
        return string.IsNullOrEmpty(input) ? defaultValue : input.Equals("y", StringComparison.CurrentCultureIgnoreCase);
    }

    private static void FirstRunConsole()
    {
        Log.Information("It appears this is your first time running VRCVideoCacher. Let's create a basic config file.");

        var autoSetup = GetUserConfirmation("Would you like to use VRCVideoCacher for only fixing YouTube videos?", true);
        if (autoSetup)
        {
            Log.Information("Basic config created. You can modify it later in the Config.json file.");
        }
        else
        {
            Config.PatchResonite = GetUserConfirmation("Would you like to enable Resonite support?", false);
        }

        if (OperatingSystem.IsWindows() && GetUserConfirmation("Would you like to add VRCVideoCacher to VRCX auto start?", true))
        {
            AutoStartShortcut.CreateShortcut();
        }

        Log.Information("You'll need to install our companion extension to fetch youtube cookies (This will fix YouTube bot errors)");
        Log.Information("Chrome: https://chromewebstore.google.com/detail/vrcvideocacher-cookies-ex/kfgelknbegappcajiflgfbjbdpbpokge");
        Log.Information("Firefox: https://addons.mozilla.org/en-US/firefox/addon/vrcvideocachercookiesexporter/");
        Log.Information("More info: https://github.com/clienthax/VRCVideoCacherBrowserExtension");
        TrySaveConfig();
    }

    private static string GetSystemLanguage()
    {
        var culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return Localizer.Languages.Contains(culture) ? culture : "en";
    }
}


public class ConfigModel
{
    // yt-dlp
    public string YtdlpWebServerUrl = "http://localhost:9696";
    public bool YtdlpUseCookies = true;
    // Opt-in to the new Beta browser extension, which supports app-triggered instant cookie
    // refresh. Off by default: most users run the legacy extension, which only pushes cookies
    // when they visit YouTube. Gates the Beta-only UI in the Cookies panel.
    public bool UseBetaExtension = false;
    // The moz-extension:// origin allowed to upload cookies; set by the first valid upload.
    // Clear it to let a reinstalled (new UUID) Firefox extension pair again.
    public string TrustedFirefoxExtensionOrigin = string.Empty;
    public bool YtdlpAutoUpdate = true;
    // Tools the user picked to run instead of the managed copies; empty uses the managed one.
    // Only applied while UseCustomUtils is on, so turning it off keeps the picks for later.
    public bool UseCustomUtils = false;
    public string YtdlpCustomPath = string.Empty;
    public string DenoCustomPath = string.Empty;
    public string FfmpegCustomPath = string.Empty;
    public bool AutoUpdateVrcVideoCacher = true;
    public string YtdlpAdditionalArgs = string.Empty;
    public string YtdlpDubLanguage = string.Empty;

    // Caching
    public string CachedAssetPath = "";
    public float CacheMaxSizeInGb = 10f;
    public bool CacheHlsPlaylists = true;
    public int CacheHlsMaxLength = 30;
    public bool CacheOnly = false;
    // URLs of JSON manifests listing direct file downloads to mirror into the cache.
    public string[] PreCacheUrls = [];
    // Video URLs (YouTube, VRDancing, ...) resolved through the normal download path
    // and queued at startup if not already cached.
    public string[] PreCacheVideos = [];

    // Patching
    public bool PatchResonite = false;
    public string ResonitePath = "";
    public bool PatchVrChat = true;
    public bool PatchChilloutVr = false;
    // ChilloutVR's yt-dlp (youtube-dl.exe); empty uses ChilloutVR_Data in its Steam install folder.
    public string ChilloutVrYtdlpPath = "";

    // Video Cacher
    public bool VideoPlayersEnabled = true;
    public bool CloseToTray = true;
    public bool StartMinimized = false;
    public bool StartWithSteamVr = true;
    public bool CookieSetupCompleted = false;
    public bool ErrorPopups = true;

    // Localization
    public string Language = "en";

    // UI state
    public bool HasShownTrayNotice = false;
    public bool HasShownSharedConfigNotice = false;

    // Plus settings (flattened)
    public int CacheDownloadRateLimitMBs = 0; // 0 = unlimited
    public int CacheDownloadIdleSeconds = 30; // 0 = disabled
    public bool CacheYouTubePreferVp9 = true; // VP9+aac in mp4 instead of h264+aac
    public List<UriRule> UriRules = DefaultRules.Create();
    public List<string> SeededDefaultRules = [];

    public static List<UriRule> GetDefaultRules() => DefaultRules.Create();
}
