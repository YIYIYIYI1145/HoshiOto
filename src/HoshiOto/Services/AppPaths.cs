using System.Text.Json;
using System.Text.Json.Serialization;

namespace HoshiOto.Services;

public static class AppPaths
{
    public static string RoamingDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HoshiOto");

    public static string LocalDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HoshiOto");

    public static string ConfigFile => Path.Combine(RoamingDir, "config.json");

    public static string LogFile => Path.Combine(LocalDir, "hoshioto.log");

    public static string WebViewDir => Path.Combine(LocalDir, "WebView2");

    public static string DefaultSunshineLog
    {
        get
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Path.Combine(pf, "Sunshine", "config", "sunshine.log");
        }
    }

    public static void EnsureLocalDir()
    {
        try { Directory.CreateDirectory(LocalDir); } catch { /* ignore */ }
    }
}

public sealed class AppConfig
{
    /// <summary>both | pc | stream</summary>
    public string AudioMode { get; set; } = "both";

    /// <summary>播放设备（电脑播放设备）的端点 ID。</summary>
    public string PcDeviceId { get; set; } = "";

    /// <summary>「仅电脑」模式下，用来让 Sunshine 静默捕获的备用播放设备；空 = 自动选择。</summary>
    public string HelperCaptureDeviceId { get; set; } = "";

    public bool AutoScreenOff { get; set; }

    /// <summary>ddc | system</summary>
    public string ScreenMethod { get; set; } = "ddc";

    /// <summary>DDC/CI 失败（或显示器不支持）时自动回退到系统息屏。</summary>
    public bool DdcFallback { get; set; } = true;

    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool AutoStart { get; set; } = false;
    public bool Notifications { get; set; } = true;

    /// <summary>可选的 Sunshine 日志路径；空 = 自动寻找默认安装位置。</summary>
    public string SunshineLogPath { get; set; } = "";

    /// <summary>旧版布尔开关（仅用于迁移）。</summary>
    public bool ScreenKeyboardAuto { get; set; } = false;

    /// <summary>屏幕键盘模式：off = 关，on = 开（始终点击输入框呼出），auto = 仅串流时自动开启、结束关闭。</summary>
    public string ScreenKeyboardMode { get; set; } = "";

    /// <summary>总览「串流性能信息」中要显示的项；空 = 全部，none = 全不显示，或逗号分隔的 id。</summary>
    public string PerfVisible { get; set; } = "";

    /// <summary>屏幕键盘配色：white（简约白）/ cream / mint / glass。</summary>
    public string KeyboardTheme { get; set; } = "white";

    /// <summary>主界面主题：pink（奶油粉，默认）/ white（简约白）。</summary>
    public string UiTheme { get; set; } = "pink";

    /// <summary>串流结束时自动锁定工作站。</summary>
    public bool LockOnStreamEnd { get; set; } = false;

    /// <summary>串流开始时切换分辨率，结束时恢复。</summary>
    public bool ResolutionSwitch { get; set; } = false;

    /// <summary>串流分辨率，例如 "1920x1080"；空 = 自动挑选。</summary>
    public string StreamResolution { get; set; } = "";

    /// <summary>串流开始时启动 Steam 大屏模式。</summary>
    public bool SteamBigPicture { get; set; } = false;

    /// <summary>电脑麦克风（非串流时使用 / 串流结束恢复）。</summary>
    public string PcMicDeviceId { get; set; } = "";

    /// <summary>串流麦克风（串流时设为默认录音设备）。</summary>
    public string StreamMicDeviceId { get; set; } = "";

    public AppConfig Clone() => new()
    {
        AudioMode = AudioMode,
        PcDeviceId = PcDeviceId,
        HelperCaptureDeviceId = HelperCaptureDeviceId,
        AutoScreenOff = AutoScreenOff,
        ScreenMethod = ScreenMethod,
        DdcFallback = DdcFallback,
        MinimizeToTray = MinimizeToTray,
        StartMinimized = StartMinimized,
        AutoStart = AutoStart,
        Notifications = Notifications,
        SunshineLogPath = SunshineLogPath,
        ScreenKeyboardAuto = ScreenKeyboardAuto,
        ScreenKeyboardMode = ScreenKeyboardMode,
        PerfVisible = PerfVisible,
        KeyboardTheme = KeyboardTheme,
        UiTheme = UiTheme,
        LockOnStreamEnd = LockOnStreamEnd,
        ResolutionSwitch = ResolutionSwitch,
        StreamResolution = StreamResolution,
        SteamBigPicture = SteamBigPicture,
        PcMicDeviceId = PcMicDeviceId,
        StreamMicDeviceId = StreamMicDeviceId,
    };

    public void Normalize()
    {
        if (AudioMode is not ("both" or "pc" or "stream")) AudioMode = "both";
        if (ScreenMethod is not ("ddc" or "system")) ScreenMethod = "ddc";
        PcDeviceId ??= "";
        HelperCaptureDeviceId ??= "";
        SunshineLogPath ??= "";
        StreamResolution ??= "";
        PcMicDeviceId ??= "";
        StreamMicDeviceId ??= "";
        PerfVisible ??= "";
        if (KeyboardTheme is not ("white" or "cream" or "mint" or "glass")) KeyboardTheme = "white";
        if (UiTheme is not ("pink" or "white" or "black" or "warm" or "forest")) UiTheme = "pink";
        if (string.IsNullOrEmpty(ScreenKeyboardMode))
            ScreenKeyboardMode = ScreenKeyboardAuto ? "on" : "auto";
        if (ScreenKeyboardMode is not ("off" or "on" or "auto"))
            ScreenKeyboardMode = "auto";
        ScreenKeyboardAuto = ScreenKeyboardMode != "off";
    }
}

public static class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
            {
                var json = File.ReadAllText(AppPaths.ConfigFile);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null) { cfg.Normalize(); return cfg; }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("读取配置失败，使用默认配置", ex);
        }
        var fresh = new AppConfig();
        fresh.Normalize();
        return fresh;
    }

    public static void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RoamingDir);
            var json = JsonSerializer.Serialize(config, JsonOptions);
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("保存配置失败", ex);
        }
    }
}

public static class AppLog
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                AppPaths.EnsureLocalDir();
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {level} {message}";
                if (ex != null) line += Environment.NewLine + ex;
                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
