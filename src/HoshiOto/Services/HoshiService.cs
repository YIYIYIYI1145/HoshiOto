using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HoshiOto.Services;

public sealed record ActivityItem(string Time, string Text);

public sealed class DeviceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDefault { get; set; }
}

public sealed class StreamPerformanceDto
{
    public string Resolution { get; set; } = "—";
    public string Codec { get; set; } = "—";
    public string Encoder { get; set; } = "—";
    public string FrameRate { get; set; } = "—";
    public string AudioBitrate { get; set; } = "—";
    public string AudioFormat { get; set; } = "—";
    public string RefreshRate { get; set; } = "—";
    public string Traffic { get; set; } = "—";
    public string Throughput { get; set; } = "—";
    public string NetworkStatus { get; set; } = "—";
}

public sealed class StateSnapshot
{
    public bool Streaming { get; set; }
    public int ElapsedSeconds { get; set; }
    public int LastDurationSeconds { get; set; }
    public bool SunshineRunning { get; set; }
    public bool LogOk { get; set; }
    public string LogPath { get; set; } = "";
    public AppConfig Config { get; set; } = new();
    public DeviceDto[] Devices { get; set; } = Array.Empty<DeviceDto>();
    public string PcDeviceName { get; set; } = "";
    public string HelperDeviceName { get; set; } = "";
    public string HelperDeviceId { get; set; } = "";
    public string AppliedAudioMode { get; set; } = "";
    public bool AppliedScreenOff { get; set; }
    public string AppliedScreenMethod { get; set; } = "";
    public int AppliedScreenCount { get; set; }
    public int MonitorCount { get; set; }
    public int DdcSupported { get; set; }
    public ActivityItem[] Activity { get; set; } = Array.Empty<ActivityItem>();
    public string Version { get; set; } = "0.1.0";
    public string Notice { get; set; } = "";
    public bool Testing { get; set; }
    public string CurrentDefaultId { get; set; } = "";
    public DeviceDto[] Microphones { get; set; } = Array.Empty<DeviceDto>();
    public bool KeyboardVisible { get; set; }
    public string[] Resolutions { get; set; } = Array.Empty<string>();
    public string CurrentResolution { get; set; } = "";
    public StreamPerformanceDto Performance { get; set; } = new();
    public SunshineStateDto Sunshine { get; set; } = new();
}

/// <summary>
/// Core orchestrator: watches Sunshine sessions and applies screen / audio automation.
/// </summary>
public sealed class HoshiService : IDisposable
{
    private readonly object _gate = new();
    private readonly AppConfig _config;
    private readonly AudioRouteService _audio = new();
    private readonly DisplayPowerService _display = new();
    private readonly DisplayResolutionService _resolution = new();
    private readonly OnScreenKeyboardService _keyboard = new();
    private readonly SunshineService _sunshine = new();
    private readonly SunshineLogWatcher _watcher;
    private readonly List<ActivityItem> _activity = new();
    private readonly System.Threading.Timer _tickTimer;
    private bool _started;
    private bool _disposed;

    // ---- session state ----
    private bool _streaming;
    private DateTime? _sessionStart;
    private int _lastDurationSeconds;
    private string _appliedAudioMode = "";
    private bool _pendingBind;
    private DateTime _pendingBindDeadline = DateTime.MinValue;
    private string _activePcId = "";
    private string _activeHelperId = "";
    private bool _stateSaved;
    private string? _savedConsole;
    private string? _savedMultimedia;
    private string? _savedDefaultId;
    private string? _savedCaptureConsole;
    private string? _savedCaptureMultimedia;
    private string? _savedCaptureCommunications;
    private Dictionary<string, bool> _origMute = new(StringComparer.OrdinalIgnoreCase);
    private bool _screenOffApplied;
    private string _appliedScreenMethod = "";
    private int _appliedScreenCount;
    private bool _testInProgress;
    private string _originalResolutionToken = "";
    private bool _resolutionApplied;
    private bool _lastKeyboardVisible;

    // ---- cached device info ----
    private List<AudioDeviceInfo> _devices = new();
    private List<AudioDeviceInfo> _microphones = new();
    private string _currentDefaultId = "";
    private string _currentMicId = "";
    private List<string> _resolutions = new();
    private string _currentResolution = "";
    private int _monitorCount;
    private int _ddcSupported;
    private string _notice = "";
    private string _perfResolution = "";
    private string _perfFps = "";
    private string _perfRefresh = "";
    private string _perfCodec = "";
    private string _perfEncoder = "";
    private string _perfAudioBitrate = "";
    private string _perfAudioFormat = "";
    private long _netBaseBytes;
    private DateTime _netBaseTime = DateTime.MinValue;
    private long _netLastBytes;
    private DateTime _netLastTime = DateTime.MinValue;
    private long _netSessionBytes;
    private double _netMbps;
    private DateTime _lastNetSample = DateTime.MinValue;
    private DateTime _lastPerfRaise = DateTime.MinValue;

    public event Action? StateChanged;
    public event Action<string, string>? ToastRequested;

    public HoshiService(AppConfig config)
    {
        _config = config;
        _config.Normalize();
        _display = new DisplayPowerService();
        _watcher = new SunshineLogWatcher(config.SunshineLogPath);
        _watcher.Line += OnLogLine;
        _watcher.Rotated += OnLogRotated;
        _watcher.StatusChanged += () => RaiseState();
        _keyboard.VisibilityChanged += OnKeyboardVisibilityChanged;
        _tickTimer = new System.Threading.Timer(_ => OnTick(), null, 120, 120);
    }

    public AppConfig GetConfigCopy()
    {
        lock (_gate) return _config.Clone();
    }

    public void SetHostHandle(IntPtr handle)
    {
        _display.HostHandle = handle;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }
        RefreshDevicesCore();
        RefreshResolutionInfo();
        // Query monitor capabilities BEFORE the watcher starts: attaching to an
        // already-running session may turn the displays off, after which DDC queries fail.
        try
        {
            var monitors = _display.GetMonitors();
            lock (_gate)
            {
                _monitorCount = monitors.Count;
                _ddcSupported = monitors.Count(m => m.DdcSupported);
            }
            AppLog.Info($"检测到 {monitors.Count} 台显示器，其中 {monitors.Count(m => m.DdcSupported)} 台支持 DDC/CI 电源模式");
        }
        catch (Exception ex)
        {
            AppLog.Error("检测显示器失败", ex);
        }

        _keyboard.SetEnabled(EffectiveScreenKeyboardAuto());
        _keyboard.Start();
        _keyboard.SetTheme(_config.KeyboardTheme);
        _keyboard.SetStreaming(_streaming);
        _lastKeyboardVisible = _keyboard.IsVisible;
        if (_config.AutoStart) HoshiService.ApplyAutoStartRegistry(true);
        _watcher.Start();
        LoadPerfFromLogTail();
        _sunshine.RefreshLocal();
        _ = RefreshSunshineLatestAsync();
        if (_sunshine.HasSavedCredentials) _ = AutoLoginSunshineAsync();
        try
        {
            lock (_gate)
            {
                if (!_streaming) ApplyIdlePcMicLocked();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("应用电脑麦克风失败: " + ex.Message);
        }
        RaiseState();
    }

    private void RefreshResolutionInfo()
    {
        try
        {
            var options = _resolution.GetResolutionOptions();
            var current = _resolution.GetCurrentLabel();
            lock (_gate)
            {
                _resolutions = options;
                _currentResolution = current;
                if (string.IsNullOrEmpty(_config.StreamResolution) || !options.Contains(_config.StreamResolution))
                {
                    _config.StreamResolution = _resolution.PickDefaultStreamResolution();
                    ConfigStore.Save(_config);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("枚举显示分辨率失败: " + ex.Message);
        }
    }

    private void OnKeyboardVisibilityChanged(bool visible)
    {
        lock (_gate)
        {
            if (_lastKeyboardVisible == visible) return;
            _lastKeyboardVisible = visible;
            AddActivity(visible ? "屏幕键盘 · 已打开" : "屏幕键盘 · 已收起");
        }
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Log events (called on the watcher thread)
    // ------------------------------------------------------------------
    private void OnLogLine(string line)
    {
        try
        {
            if (line.Contains("New streaming session started", StringComparison.Ordinal))
            {
                HandleSessionStart();
            }
            else if (line.Contains("CLIENT DISCONNECTED", StringComparison.Ordinal))
            {
                HandleSessionEnd();
            }
            else if (line.Contains("Audio mixer format is", StringComparison.Ordinal) ||
                     line.Contains("Audio capture format is", StringComparison.Ordinal) ||
                     line.Contains("Opus initialized", StringComparison.Ordinal))
            {
                HandleAudioInit();
            }
            if (IsPerfLogLine(line))
            {
                lock (_gate) ParsePerfLineLocked(line);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("处理 Sunshine 事件失败: " + line, ex);
        }
    }

    private void OnLogRotated()
    {
        lock (_gate)
        {
            if (_streaming)
            {
                // The Sunshine process restarted; the old session is gone.
                HandleSessionEnd();
            }
        }
    }

    private void HandleSessionStart()
    {
        lock (_gate)
        {
            if (_disposed) return;
            bool isNew = !_streaming;
            if (isNew)
            {
                _streaming = true;
                _sessionStart = DateTime.Now;
                _notice = "";
                ResetPerformanceLocked();
                SaveOriginalAudioState();
                AddActivity("检测到串流开始");
                AppLog.Info("Sunshine 会话开始");
            }
            else
            {
                AddActivity("检测到新的串流会话");
                AppLog.Info("Sunshine 新会话开始（会话仍在进行中）");
            }
            _keyboard.SetEnabled(EffectiveScreenKeyboardAuto());
            _keyboard.SetStreaming(true);

            ApplyAudioAtSessionStart();

            if (isNew && _config.ResolutionSwitch)
            {
                ApplyResolutionForSession();
            }

            if (isNew && _config.AutoScreenOff)
            {
                TryScreenOff();
            }

            if (isNew && _config.SteamBigPicture)
            {
                TryLaunchSteamBigPicture();
            }

            RaiseState();
        }
    }

    private void HandleAudioInit()
    {
        lock (_gate)
        {
            if (!_streaming || !_pendingBind) return;
            CompletePendingBind();
        }
    }

    private void HandleSessionEnd()
    {
        lock (_gate)
        {
            if (!_streaming) return;
            _streaming = false;
            _pendingBind = false;
            _keyboard.SetEnabled(EffectiveScreenKeyboardAuto());
            _keyboard.SetStreaming(false);
            if (_sessionStart != null)
                _lastDurationSeconds = (int)Math.Max(0, (DateTime.Now - _sessionStart.Value).TotalSeconds);
            _sessionStart = null;

            RestoreAudioState();
            ApplyIdlePcMicLocked();

            bool screenWasOff = _screenOffApplied;
            if (screenWasOff)
            {
                WakeScreenCore();
            }

            _appliedAudioMode = "";
            _activePcId = "";
            _activeHelperId = "";
            _appliedScreenMethod = "";
            _appliedScreenCount = 0;

            RestoreResolutionIfNeeded();

            AddActivity(screenWasOff ? "串流结束 · 已恢复音频并唤醒显示器" : "串流结束 · 已恢复音频");
            AppLog.Info("Sunshine 会话结束，已恢复状态");
            RaiseState();

            if (_config.LockOnStreamEnd)
            {
                TryLockWorkstation();
            }
        }
    }

    // ------------------------------------------------------------------
    //  Audio routing
    // ------------------------------------------------------------------
    private void SaveOriginalAudioState()
    {
        if (_stateSaved) return;
        var (console, mm) = _audio.GetDefaultIds();
        var (capCon, capMm, capComm) = _audio.GetDefaultCaptureIds();
        _savedConsole = console;
        _savedMultimedia = mm;
        _savedDefaultId = mm ?? console;
        _savedCaptureConsole = capCon;
        _savedCaptureMultimedia = capMm;
        _savedCaptureCommunications = capComm;
        _origMute = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var devices = _audio.GetActiveDevices(out _);
        foreach (var d in devices)
        {
            if (_audio.TryGetMute(d.Id, out bool m)) _origMute[d.Id] = m;
        }
        _stateSaved = true;
    }

    private void SetMuteToOriginal(string id)
    {
        bool mute = _origMute.TryGetValue(id, out bool m) && m;
        _audio.SetMute(id, mute);
    }

    private void RestoreAudioState()
    {
        if (!_stateSaved) return;
        try
        {
            _audio.RestoreDefaults(_savedConsole, _savedMultimedia);
            _audio.RestoreCaptureDefaults(_savedCaptureConsole, _savedCaptureMultimedia, _savedCaptureCommunications);
            foreach (var kv in _origMute)
            {
                _audio.SetMute(kv.Key, kv.Value);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复音频状态失败", ex);
        }
        _stateSaved = false;
        _savedConsole = null;
        _savedMultimedia = null;
        _savedDefaultId = null;
        _savedCaptureConsole = null;
        _savedCaptureMultimedia = null;
        _savedCaptureCommunications = null;
        _origMute = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    }

    private AudioDeviceInfo? ResolvePcDevice()
    {
        if (_devices.Count == 0) RefreshDevicesCore();
        if (!string.IsNullOrEmpty(_config.PcDeviceId))
        {
            var found = _devices.FirstOrDefault(d => string.Equals(d.Id, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
        }
        // Config points at a device that is gone: fall back to the current default.
        var fallback = _devices.FirstOrDefault(d => string.Equals(d.Id, _currentDefaultId, StringComparison.OrdinalIgnoreCase)) ?? _devices.FirstOrDefault();
        if (fallback != null)
        {
            _config.PcDeviceId = fallback.Id;
            ConfigStore.Save(_config);
            AppLog.Warn("配置中的播放设备不可用，已改用: " + fallback.Name);
        }
        return fallback;
    }

    private void ApplyAudioAtSessionStart()
    {
        var mode = _config.AudioMode is "both" or "pc" or "stream" ? _config.AudioMode : "both";
        _appliedAudioMode = mode;
        _pendingBind = false;
        var pc = ResolvePcDevice();
        if (pc == null)
        {
            _appliedAudioMode = "";
            _notice = "找不到可用的播放设备，无法切换音频";
            AddActivity("音频未生效 · 没有可用的播放设备");
            return;
        }
        _activePcId = pc.Id;

        switch (mode)
        {
            case "both":
                _audio.SetDefault(pc.Id);
                SetMuteToOriginal(pc.Id);
                AddActivity($"音频 · 同时输出（{pc.Name}）");
                break;

            case "stream":
                _audio.SetDefault(pc.Id);
                _audio.SetMute(pc.Id, true);
                AddActivity($"音频 · 仅串流设备（已静音 {pc.Name}）");
                break;

            case "pc":
                var helper = _audio.FindHelper(pc.Id, _config.HelperCaptureDeviceId);
                if (helper == null)
                {
                    _appliedAudioMode = "both";
                    _notice = "没有另一台播放设备可用于「仅电脑」模式，本次已按「同时」处理";
                    _audio.SetDefault(pc.Id);
                    SetMuteToOriginal(pc.Id);
                    AddActivity("音频 · 仅电脑不可用（缺少第二台播放设备），已回退为同时");
                    RaiseToast("没有可用的第二台播放设备，「仅电脑」本次未生效", "error");
                    break;
                }
                _activeHelperId = helper.Id;
                if (!_origMute.ContainsKey(helper.Id) && _audio.TryGetMute(helper.Id, out bool hm))
                    _origMute[helper.Id] = hm;
                _audio.SetMute(helper.Id, true);
                bool ok = _audio.SetDefault(helper.Id);
                _pendingBind = true;
                _pendingBindDeadline = DateTime.UtcNow.AddMilliseconds(2600);
                AddActivity($"音频 · 仅电脑（静默捕获：{helper.Name}）");
                if (!ok)
                {
                    _notice = "未能切换到静默捕获设备，本次「仅电脑」可能不生效";
                    AppLog.Error("SetDefault(helper) 失败: " + helper.Name);
                }
                AppLog.Info($"仅电脑模式：已临时切到静默捕获设备 [{helper.Name}]，等待 Sunshine 音频初始化后切回 [{pc.Name}]");
                break;
        }

        ApplyStreamMicrophoneLocked();
    }

    private void CompletePendingBind()
    {
        if (!_pendingBind) return;
        _pendingBind = false;
        if (string.IsNullOrEmpty(_activePcId)) return;
        bool ok = _audio.SetDefault(_activePcId);
        AppLog.Info("音频初始化完成，切回电脑设备: " + ok);
        AddActivity(ok ? "声音已交给 Sunshine · 切回电脑设备" : "切回电脑设备失败");
        RaiseState();
    }

    private void OnTick()
    {
        if (_disposed) return;
        bool raise = false;
        lock (_gate)
        {
            if (_pendingBind && _streaming && DateTime.UtcNow >= _pendingBindDeadline)
            {
                AppLog.Warn("等待 Sunshine 音频初始化超时，直接切回电脑设备");
                CompletePendingBind();
            }
            if (_streaming)
            {
                UpdateNetworkStatsLocked();
                if ((DateTime.UtcNow - _lastPerfRaise).TotalMilliseconds >= 1000)
                {
                    _lastPerfRaise = DateTime.UtcNow;
                    raise = true;
                }
            }
        }
        if (raise) RaiseState();
    }

    // ------------------------------------------------------------------
    //  Stream performance (host-visible part; client-only metrics stay "—")
    // ------------------------------------------------------------------
    private static bool IsPerfLogLine(string line)
    {
        return line.Contains("Desktop resolution [", StringComparison.Ordinal) ||
               line.Contains("Requested frame rate [", StringComparison.Ordinal) ||
               line.Contains("Display refresh rate [", StringComparison.Ordinal) ||
               line.Contains("Creating encoder [", StringComparison.Ordinal) ||
               line.Contains("NvEnc: created encoder", StringComparison.Ordinal) ||
               line.Contains("Opus initialized", StringComparison.Ordinal);
    }

    private void ParsePerfLineLocked(string line)
    {
        try
        {
            Match m;
            m = Regex.Match(line, @"Desktop resolution \[(\d+)x(\d+)\]");
            if (m.Success)
            {
                _perfResolution = m.Groups[1].Value + " × " + m.Groups[2].Value;
                return;
            }
            m = Regex.Match(line, @"Display refresh rate \[([\d.]+)Hz\]");
            if (m.Success)
            {
                _perfRefresh = m.Groups[1].Value + " Hz";
                return;
            }
            m = Regex.Match(line, @"Requested frame rate \[(\d+)fps\]");
            if (m.Success)
            {
                _perfFps = m.Groups[1].Value + " fps";
                return;
            }
            m = Regex.Match(line, @"Creating encoder \[([^\]]+)\]");
            if (m.Success)
            {
                string raw = m.Groups[1].Value;
                string lower = raw.ToLowerInvariant();
                if (lower.Contains("hevc")) _perfCodec = "HEVC (H.265)";
                else if (lower.Contains("h264")) _perfCodec = "H.264 (AVC)";
                else if (lower.Contains("av1")) _perfCodec = "AV1";
                else _perfCodec = raw;
                _perfEncoder = lower.Contains("nvenc") ? "NVIDIA NvEnc" : raw;
                return;
            }
            if (line.Contains("NvEnc: created encoder", StringComparison.Ordinal))
            {
                _perfEncoder = "NVIDIA NvEnc";
                return;
            }
            m = Regex.Match(line, @"Opus initialized:\s*(\d+)\s*kHz,\s*(\d+)\s*channels,\s*(\d+)\s*kbps");
            if (m.Success)
            {
                _perfAudioBitrate = m.Groups[3].Value + " kbps";
                _perfAudioFormat = "Opus · " + m.Groups[1].Value + " kHz · " + m.Groups[2].Value + " 声道";
            }
        }
        catch { }
    }

    private void ResetPerformanceLocked()
    {
        _perfResolution = "";
        _perfFps = "";
        _perfRefresh = "";
        _perfCodec = "";
        _perfEncoder = "";
        _perfAudioBitrate = "";
        _perfAudioFormat = "";
        _netBaseBytes = 0;
        _netBaseTime = DateTime.MinValue;
        _netLastBytes = 0;
        _netLastTime = DateTime.MinValue;
        _netSessionBytes = 0;
        _netMbps = 0;
        _lastNetSample = DateTime.MinValue;
        _lastPerfRaise = DateTime.MinValue;
    }

    /// <summary>On startup the watcher only seeks to EOF; read the latest session block for its metrics.</summary>
    private void LoadPerfFromLogTail()
    {
        try
        {
            string? path = _watcher.ResolvedPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            string tail;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, fs.Length - 640 * 1024);
                fs.Seek(start, SeekOrigin.Begin);
                using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
                tail = sr.ReadToEnd();
            }
            var lines = tail.Replace("\r\n", "\n").Split('\n');
            int last = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("New streaming session started", StringComparison.Ordinal)) last = i;
            }
            if (last < 0) return;
            lock (_gate)
            {
                for (int i = last + 1; i < lines.Length; i++)
                {
                    if (IsPerfLogLine(lines[i])) ParsePerfLineLocked(lines[i]);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取串流性能日志失败: " + ex.Message);
        }
    }

    private static long ReadNetworkBytes()
    {
        try
        {
            long withGateway = 0, fallback = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var st = ni.GetIPv4Statistics();
                    long b = (long)st.BytesReceived + (long)st.BytesSent;
                    fallback += b;
                    if (ni.GetIPProperties().GatewayAddresses.Count > 0) withGateway += b;
                }
                catch { }
            }
            return withGateway > 0 ? withGateway : fallback;
        }
        catch { return 0; }
    }

    private void UpdateNetworkStatsLocked()
    {
        if (!_streaming) return;
        var now = DateTime.UtcNow;
        if (_lastNetSample != DateTime.MinValue && (now - _lastNetSample).TotalMilliseconds < 800) return;
        _lastNetSample = now;
        long total = ReadNetworkBytes();
        if (_netBaseTime == DateTime.MinValue)
        {
            _netBaseTime = now;
            _netBaseBytes = total;
            _netLastBytes = total;
            _netLastTime = now;
            _netSessionBytes = 0;
            _netMbps = 0;
            return;
        }
        _netSessionBytes = Math.Max(0, total - _netBaseBytes);
        double dt = (now - _netLastTime).TotalSeconds;
        if (dt > 0.05)
        {
            _netMbps = Math.Max(0, (total - _netLastBytes) * 8.0 / dt / 1_000_000.0);
        }
        _netLastBytes = total;
        _netLastTime = now;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (mb / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
    }

    public void SetPerfVisible(string raw)
    {
        string val = (raw ?? "").Trim();
        if (val.Length > 400) val = val.Substring(0, 400);
        lock (_gate)
        {
            if (_config.PerfVisible == val) return;
            _config.PerfVisible = val;
            ConfigStore.Save(_config);
        }
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Screen power
    // ------------------------------------------------------------------
    private void TryScreenOff()
    {
        if (_screenOffApplied) return;
        var res = _display.TurnOff(_config.ScreenMethod, _config.DdcFallback);
        if (res.ok)
        {
            _screenOffApplied = true;
            _appliedScreenMethod = res.used;
            _appliedScreenCount = res.count;
            _notice = "";
            AddActivity("息屏 · " + res.message);
            AppLog.Info("息屏成功: " + res.message);
            RaiseToast(res.message, "success");
        }
        else
        {
            _notice = res.message;
            AddActivity("息屏失败 · " + res.message);
            AppLog.Warn("息屏失败: " + res.message);
            RaiseToast(res.message, "error");
        }
    }

    private void WakeScreenCore()
    {
        string method = string.IsNullOrEmpty(_appliedScreenMethod) ? "ddc" : _appliedScreenMethod;
        _screenOffApplied = false;
        _appliedScreenMethod = "";
        _appliedScreenCount = 0;
        try
        {
            _display.Wake(method);
        }
        catch (Exception ex)
        {
            AppLog.Error("唤醒显示器失败", ex);
        }
        AddActivity("显示器已唤醒");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    private void TryLockWorkstation()
    {
        try
        {
            bool ok = LockWorkStation();
            AddActivity(ok ? "串流结束 · 已锁定屏幕" : "锁屏失败");
            AppLog.Info("LockWorkStation: " + ok);
        }
        catch (Exception ex)
        {
            AppLog.Error("锁屏失败", ex);
        }
    }

    // ------------------------------------------------------------------
    //  Resolution switching
    // ------------------------------------------------------------------
    private void ApplyResolutionForSession()
    {
        if (_resolutionApplied) return;
        try
        {
            string target = _config.StreamResolution;
            if (string.IsNullOrWhiteSpace(target)) target = _resolution.PickDefaultStreamResolution();
            if (string.IsNullOrWhiteSpace(target))
            {
                AddActivity("分辨率 · 没有可用的目标分辨率");
                return;
            }
            _originalResolutionToken = _resolution.GetCurrentToken();
            var (ok, msg) = _resolution.Apply(target);
            if (ok)
            {
                _resolutionApplied = true;
                AddActivity("分辨率 · 已切换为 " + msg);
            }
            else
            {
                AddActivity("分辨率 · " + msg);
                AppLog.Warn("分辨率切换失败: " + msg);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("应用分辨率失败", ex);
        }
    }

    private void RestoreResolutionIfNeeded()
    {
        if (!_resolutionApplied) return;
        _resolutionApplied = false;
        try
        {
            if (string.IsNullOrWhiteSpace(_originalResolutionToken)) return;
            var original = _originalResolutionToken;
            _originalResolutionToken = "";
            var (ok, msg) = _resolution.Apply(original);
            AddActivity(ok ? "分辨率 · 已恢复原设置" : "分辨率恢复失败 · " + msg);
            if (!ok) AppLog.Warn("恢复分辨率失败: " + msg);
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复分辨率失败", ex);
        }
    }

    public void SetResolutionSwitch(bool on)
    {
        lock (_gate)
        {
            if (_config.ResolutionSwitch == on) return;
            _config.ResolutionSwitch = on;
            ConfigStore.Save(_config);
            if (_streaming)
            {
                if (on) ApplyResolutionForSession();
                else RestoreResolutionIfNeeded();
            }
            RaiseState();
        }
    }

    public void SetStreamResolution(string resolution)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(resolution) || !_resolutions.Contains(resolution)) return;
            if (_config.StreamResolution == resolution) return;
            _config.StreamResolution = resolution;
            ConfigStore.Save(_config);
            if (_streaming && _config.ResolutionSwitch)
            {
                if (!_resolutionApplied) ApplyResolutionForSession();
                else
                {
                    var (ok, msg) = _resolution.Apply(resolution);
                    AddActivity(ok ? "分辨率 · 已切换为 " + msg : "分辨率 · " + msg);
                }
            }
            RaiseState();
        }
    }

    // ------------------------------------------------------------------
    //  Steam Big Picture
    // ------------------------------------------------------------------
    private void TryLaunchSteamBigPicture()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "steam://open/bigpicture", UseShellExecute = true });
            AddActivity("Steam 大屏模式 · 已启动");
            AppLog.Info("已请求启动 Steam 大屏模式");
        }
        catch (Exception ex)
        {
            AppLog.Warn("启动 Steam 大屏模式失败: " + ex.Message);
            AddActivity("Steam 大屏模式 · 启动失败");
        }
    }

    // ------------------------------------------------------------------
    //  On-screen keyboard
    // ------------------------------------------------------------------
    private bool EffectiveScreenKeyboardAuto()
    {
        return _config.ScreenKeyboardMode == "on" ||
               (_config.ScreenKeyboardMode == "auto" && _streaming);
    }

    /// <summary>屏幕键盘模式：off / on / auto（仅串流时自动开启，结束自动关闭）。</summary>
    public void SetScreenKeyboardMode(string mode)
    {
        if (mode is not ("off" or "on" or "auto")) return;
        lock (_gate)
        {
            if (_config.ScreenKeyboardMode == mode) return;
            _config.ScreenKeyboardMode = mode;
            _config.ScreenKeyboardAuto = mode != "off";
            ConfigStore.Save(_config);
            _keyboard.SetEnabled(EffectiveScreenKeyboardAuto());
        }
        RaiseState();
    }

    // 旧消息兼容：true = 开，false = 关
    public void SetScreenKeyboardAuto(bool on) => SetScreenKeyboardMode(on ? "on" : "off");

    public void SetKeyboardTheme(string theme)
    {
        if (theme is not ("white" or "cream" or "mint" or "glass")) return;
        lock (_gate)
        {
            if (_config.KeyboardTheme == theme) return;
            _config.KeyboardTheme = theme;
            ConfigStore.Save(_config);
        }
        _keyboard.SetTheme(theme);
        RaiseState();
    }

    public void SetUiTheme(string theme)
    {
        if (theme is not ("pink" or "white" or "black" or "warm" or "forest")) return;
        lock (_gate)
        {
            if (_config.UiTheme == theme) return;
            _config.UiTheme = theme;
            ConfigStore.Save(_config);
        }
        RaiseState();
    }

    public void ToggleScreenKeyboard()
    {
        bool visible = _keyboard.IsVisible;
        if (visible)
        {
            _keyboard.Hide();
            RaiseToast("屏幕键盘已收起", "info");
        }
        else
        {
            bool ok = _keyboard.Show();
            RaiseToast(ok ? "屏幕键盘已打开" : "无法打开屏幕键盘", ok ? "info" : "error");
        }
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Microphone
    // ------------------------------------------------------------------
    // M1：电脑麦克风（非串流时）与串流麦克风（串流期间）两路独立选择。
    // 调用方需持有 _gate。
    private bool ApplyIdlePcMicLocked()
    {
        string wanted = _config.PcMicDeviceId ?? "";
        if (wanted.Length == 0) return false;
        var mic = _microphones.FirstOrDefault(m => string.Equals(m.Id, wanted, StringComparison.OrdinalIgnoreCase));
        if (mic == null) return false;
        if (string.Equals(wanted, _currentMicId, StringComparison.OrdinalIgnoreCase)) return true;
        bool ok = _audio.SetDefaultCapture(wanted);
        if (ok)
        {
            _currentMicId = wanted;
            AddActivity("电脑麦克风 · " + mic.Name);
            AppLog.Info("已将默认麦克风设为电脑麦克风: " + mic.Name);
        }
        return ok;
    }

    // 调用方需持有 _gate。
    private bool ApplyStreamMicrophoneLocked()
    {
        string wanted = _config.StreamMicDeviceId ?? "";
        if (wanted.Length == 0) return false;
        var mic = _microphones.FirstOrDefault(m => string.Equals(m.Id, wanted, StringComparison.OrdinalIgnoreCase));
        if (mic == null)
        {
            AppLog.Warn("串流麦克风不可用: " + wanted);
            return false;
        }
        bool ok = _audio.SetDefaultCapture(wanted);
        if (ok)
        {
            _currentMicId = wanted;
            AddActivity("串流麦克风 · " + mic.Name);
            AppLog.Info("串流开始，默认麦克风切为串流麦克风: " + mic.Name);
        }
        else
        {
            AppLog.Warn("切换串流麦克风失败: " + mic.Name);
        }
        return ok;
    }

    /// <summary>电脑麦克风：非串流时使用，串流结束后恢复。</summary>
    public void SetPcMicrophone(string id)
    {
        string? name;
        bool streaming;
        bool ok = false;
        lock (_gate)
        {
            name = _microphones.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))?.Name;
            if (name == null) return;
            streaming = _streaming;
            if (!string.Equals(_config.PcMicDeviceId, id, StringComparison.OrdinalIgnoreCase))
            {
                _config.PcMicDeviceId = id;
                ConfigStore.Save(_config);
            }
            if (!streaming) ok = ApplyIdlePcMicLocked();
        }
        if (streaming)
            RaiseToast("电脑麦克风已保存，串流结束后生效 · " + name, "info");
        else if (ok)
            RaiseToast("电脑麦克风已切换 · " + name, "success");
        else
            RaiseToast("电脑麦克风切换失败", "error");
        RaiseState();
    }

    /// <summary>串流麦克风：串流期间自动设为默认输入；串流中修改会立即切换。</summary>
    public void SetStreamMicrophone(string id)
    {
        string? name;
        bool streaming;
        bool ok = true;
        lock (_gate)
        {
            name = _microphones.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))?.Name;
            if (name == null) return;
            streaming = _streaming;
            if (!string.Equals(_config.StreamMicDeviceId, id, StringComparison.OrdinalIgnoreCase))
            {
                _config.StreamMicDeviceId = id;
                ConfigStore.Save(_config);
            }
            if (streaming) ok = ApplyStreamMicrophoneLocked();
        }
        if (!streaming)
            RaiseToast("串流麦克风已保存，串流时自动使用 · " + name, "info");
        else if (ok)
            RaiseToast("串流麦克风已切换 · " + name, "success");
        else
            RaiseToast("串流麦克风切换失败", "error");
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Public commands (called from the UI thread)
    // ------------------------------------------------------------------
    public void WakeNow()
    {
        lock (_gate)
        {
            if (!_screenOffApplied)
            {
                RaiseToast("显示器现在是醒着的", "info");
                return;
            }
            WakeScreenCore();
            RaiseToast("显示器已唤醒", "success");
            RaiseState();
        }
    }

    public async Task TestScreenOffAsync()
    {
        lock (_gate)
        {
            if (_testInProgress)
            {
                RaiseToast("息屏测试正在进行中…", "info");
                return;
            }
            if (_streaming)
            {
                RaiseToast("串流进行中，正在按设定自动息屏，无需测试", "info");
                return;
            }
            _testInProgress = true;
            RaiseState();
        }

        var res = _display.TurnOff(_config.ScreenMethod, _config.DdcFallback);
        if (!res.ok)
        {
            lock (_gate) _testInProgress = false;
            RaiseToast("测试失败 · " + res.message, "error");
            RaiseState();
            return;
        }
        AppLog.Info("息屏测试: " + res.message);
        RaiseToast("息屏测试中 · 约 4 秒后自动唤醒", "info");
        try
        {
            await Task.Delay(4500).ConfigureAwait(false);
        }
        finally
        {
            try { _display.Wake(res.used); } catch (Exception ex) { AppLog.Error("测试唤醒失败", ex); }
            lock (_gate) _testInProgress = false;
        }
        RaiseToast("测试结束 · 显示器已重新亮起", "success");
        RaiseState();
    }

    public void SetAudioMode(string mode)
    {
        if (mode is not ("both" or "pc" or "stream")) return;
        lock (_gate)
        {
            if (_config.AudioMode == mode) return;
            _config.AudioMode = mode;
            ConfigStore.Save(_config);
            bool deferred = _streaming && _appliedAudioMode != mode;
            if (deferred) RaiseToast("已保存 · 新的音频去向将在下一次串流开始时生效", "info");
            RaiseState();
        }
    }

    public void SetPcDevice(string id)
    {
        lock (_gate)
        {
            if (id == null) return;
            if (!_devices.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))) return;
            if (string.Equals(_config.PcDeviceId, id, StringComparison.OrdinalIgnoreCase)) return;
            _config.PcDeviceId = id;
            if (string.Equals(_config.HelperCaptureDeviceId, id, StringComparison.OrdinalIgnoreCase))
                _config.HelperCaptureDeviceId = "";
            ConfigStore.Save(_config);
            if (_streaming)
                RaiseToast("已保存 · 设备更改将在下一次串流开始时生效", "info");
            RaiseState();
        }
    }

    public void SetHelperDevice(string id)
    {
        lock (_gate)
        {
            id ??= "";
            if (!string.IsNullOrEmpty(id) && !_devices.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))) return;
            if (string.Equals(id, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase)) return;
            if (_config.HelperCaptureDeviceId == id) return;
            _config.HelperCaptureDeviceId = id;
            ConfigStore.Save(_config);
            RaiseState();
        }
    }

    public void SetAutoScreenOff(bool on)
    {
        lock (_gate)
        {
            if (_config.AutoScreenOff == on) return;
            _config.AutoScreenOff = on;
            ConfigStore.Save(_config);
            if (_streaming)
            {
                if (on && !_screenOffApplied)
                {
                    TryScreenOff();
                }
                else if (!on && _screenOffApplied)
                {
                    WakeScreenCore();
                    RaiseToast("已关闭自动息屏 · 显示器已唤醒", "info");
                }
            }
            RaiseState();
        }
    }

    public void SetScreenMethod(string method)
    {
        if (method is not ("ddc" or "system")) return;
        lock (_gate)
        {
            if (_config.ScreenMethod == method) return;
            _config.ScreenMethod = method;
            ConfigStore.Save(_config);
            RaiseState();
        }
    }

    public void SetDdcFallback(bool on)
    {
        lock (_gate)
        {
            if (_config.DdcFallback == on) return;
            _config.DdcFallback = on;
            ConfigStore.Save(_config);
            RaiseState();
        }
    }

    public void SetMinimizeToTray(bool on) => SetSimpleConfig(c => c.MinimizeToTray = on);
    public void SetStartMinimized(bool on) => SetSimpleConfig(c => c.StartMinimized = on);
    public void SetNotifications(bool on) => SetSimpleConfig(c => c.Notifications = on);
    public void SetLockOnStreamEnd(bool on) => SetSimpleConfig(c => c.LockOnStreamEnd = on);
    public void SetSteamBigPicture(bool on) => SetSimpleConfig(c => c.SteamBigPicture = on);

    private void SetSimpleConfig(Action<AppConfig> mutate)
    {
        lock (_gate)
        {
            mutate(_config);
            ConfigStore.Save(_config);
            RaiseState();
        }
    }

    public void SetAutoStart(bool on)
    {
        lock (_gate)
        {
            if (_config.AutoStart == on) return;
            _config.AutoStart = on;
            ConfigStore.Save(_config);
            ApplyAutoStartRegistry(on);
            RaiseState();
        }
    }

    public static void ApplyAutoStartRegistry(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (on)
            {
                var exe = Environment.ProcessPath ?? "";
                if (exe.Length == 0) return;
                key.SetValue("HoshiOto", $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue("HoshiOto", throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("设置开机自启失败", ex);
        }
    }

    public void RefreshDevices()
    {
        RefreshDevicesCore();
        lock (_gate)
        {
            if (!_streaming) ApplyIdlePcMicLocked();
            RaiseState();
        }
    }

    private void RefreshDevicesCore()
    {
        try
        {
            var list = _audio.GetActiveDevices(out string? defId);
            var micList = _audio.GetActiveCaptureDevices(out string? micDefId);
            lock (_gate)
            {
                _devices = list;
                _currentDefaultId = defId ?? "";
                _microphones = micList;
                _currentMicId = micDefId ?? "";
                bool pcValid = list.Any(d => string.Equals(d.Id, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase));
                if (!pcValid)
                {
                    var fallback = list.FirstOrDefault(d => string.Equals(d.Id, _currentDefaultId, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
                    if (fallback != null)
                    {
                        _config.PcDeviceId = fallback.Id;
                        ConfigStore.Save(_config);
                    }
                }
                if (!string.IsNullOrEmpty(_config.HelperCaptureDeviceId) &&
                    (!list.Any(d => string.Equals(d.Id, _config.HelperCaptureDeviceId, StringComparison.OrdinalIgnoreCase)) ||
                     string.Equals(_config.HelperCaptureDeviceId, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    _config.HelperCaptureDeviceId = "";
                    ConfigStore.Save(_config);
                }
                bool pcMicValid = !string.IsNullOrEmpty(_config.PcMicDeviceId) &&
                                  micList.Any(d => string.Equals(d.Id, _config.PcMicDeviceId, StringComparison.OrdinalIgnoreCase));
                if (!pcMicValid)
                {
                    _config.PcMicDeviceId = _currentMicId;
                    ConfigStore.Save(_config);
                }
                bool streamMicValid = !string.IsNullOrEmpty(_config.StreamMicDeviceId) &&
                                      micList.Any(d => string.Equals(d.Id, _config.StreamMicDeviceId, StringComparison.OrdinalIgnoreCase));
                if (!streamMicValid)
                {
                    _config.StreamMicDeviceId = _config.PcMicDeviceId;
                    ConfigStore.Save(_config);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("刷新音频设备失败", ex);
        }
    }

    public void ClearActivity()
    {
        lock (_gate) _activity.Clear();
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Sunshine deployment + config (A/B, S2/S3)
    // ------------------------------------------------------------------
    private async Task RefreshSunshineLatestAsync()
    {
        try { await _sunshine.RefreshLatestAsync(); } catch { }
        RaiseState();
    }

    private async Task AutoLoginSunshineAsync()
    {
        try { await _sunshine.AutoLoginAsync(RaiseState); } catch { }
        RaiseState();
    }

    public async Task RefreshSunshineAsync()
    {
        _sunshine.RefreshLocal();
        await _sunshine.RefreshLatestAsync();
        RaiseState();
    }

    public async Task DeploySunshineMsiAsync()
    {
        await _sunshine.DeployMsiAsync(RaiseState);
        RaiseState();
    }

    public async Task DeploySunshineWingetAsync()
    {
        await _sunshine.DeployWingetAsync(RaiseState);
        RaiseState();
    }

    public async Task SunshineConfigLoginAsync(string username, string password)
    {
        await _sunshine.ConfigLoginAsync(username, password, RaiseState);
        RaiseState();
    }

    public async Task SunshineConfigSaveAsync(string username, string password, Dictionary<string, string> changes)
    {
        await _sunshine.ConfigSaveAsync(username, password, changes, RaiseState);
        RaiseState();
    }

    public void SetSunshineRemember(bool on)
    {
        _sunshine.SetRememberCredentials(on);
        RaiseState();
    }

    public async Task RefreshSunshinePairingsAsync()
    {
        await _sunshine.RefreshPairingsAsync(RaiseState);
        RaiseState();
    }

    public async Task SubmitSunshinePinAsync(string pairingId, string pin)
    {
        await _sunshine.SubmitPinAsync(pairingId, pin, RaiseState);
        RaiseState();
    }

    public async Task CancelSunshinePairingAsync(string pairingId)
    {
        await _sunshine.CancelPairingAsync(pairingId, RaiseState);
        RaiseState();
    }

    public async Task RepairSunshineDuplicatePairingsAsync()
    {
        await _sunshine.RepairDuplicatePairingsAsync(RaiseState);
        RaiseState();
    }

    public async Task EndSunshineStreamAsync()
    {
        var (ok, msg) = await _sunshine.CloseRunningApplicationAsync();
        if (!ok)
        {
            RaiseToast(msg, "error");
            RaiseState();
            return;
        }
        RaiseToast(msg, "success");
        await Task.Delay(1800);
        bool stillStreaming;
        lock (_gate) stillStreaming = _streaming;
        if (stillStreaming)
        {
            var (ok2, msg2) = await _sunshine.RestartProcessAsync();
            RaiseToast(msg2, ok2 ? "success" : "error");
        }
        RaiseState();
    }

    public async Task ControlSunshineServiceAsync(string action)
    {
        var (ok, msg) = await _sunshine.ControlServiceAsync(action, RaiseState);
        RaiseToast(msg, ok ? "success" : "error");
        _sunshine.RefreshLocal();
        RaiseState();
    }

    // ------------------------------------------------------------------
    //  Snapshot / events
    // ------------------------------------------------------------------
    public StateSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            var cfg = _config.Clone();
            var devDtos = _devices.Select(d => new DeviceDto
            {
                Id = d.Id,
                Name = d.Name,
                IsDefault = string.Equals(d.Id, _currentDefaultId, StringComparison.OrdinalIgnoreCase),
            }).ToArray();

            string pcName = _devices.FirstOrDefault(d => string.Equals(d.Id, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase))?.Name ?? "";
            string helperId = "";
            string helperName = "";
            if (!string.IsNullOrEmpty(_config.HelperCaptureDeviceId) &&
                _devices.Any(d => string.Equals(d.Id, _config.HelperCaptureDeviceId, StringComparison.OrdinalIgnoreCase)) &&
                !string.Equals(_config.HelperCaptureDeviceId, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                helperId = _config.HelperCaptureDeviceId;
                helperName = _devices.First(d => string.Equals(d.Id, helperId, StringComparison.OrdinalIgnoreCase)).Name;
            }
            else
            {
                var auto = _devices.FirstOrDefault(d => !string.Equals(d.Id, _config.PcDeviceId, StringComparison.OrdinalIgnoreCase));
                if (auto != null) { helperId = auto.Id; helperName = auto.Name; }
            }

            int elapsed = 0;
            if (_streaming && _sessionStart != null)
                elapsed = (int)Math.Max(0, (DateTime.Now - _sessionStart.Value).TotalSeconds);

            bool sunshineRunning;
            try { sunshineRunning = Process.GetProcessesByName("sunshine").Length > 0; }
            catch { sunshineRunning = false; }

            UpdateNetworkStatsLocked();
            string Dash(string v) => string.IsNullOrEmpty(v) ? "—" : v;
            var perf = new StreamPerformanceDto
            {
                Resolution = Dash(_perfResolution),
                Codec = Dash(_perfCodec),
                Encoder = Dash(_perfEncoder),
                FrameRate = Dash(_perfFps),
                AudioBitrate = Dash(_perfAudioBitrate),
                AudioFormat = Dash(_perfAudioFormat),
                RefreshRate = Dash(_perfRefresh),
                Traffic = _streaming
                    ? (_netBaseTime == DateTime.MinValue ? "—" : FormatBytes(_netSessionBytes))
                    : "—",
                Throughput = _streaming && _netBaseTime != DateTime.MinValue
                    ? _netMbps.ToString("0.0", CultureInfo.InvariantCulture) + " Mbps"
                    : "—",
                NetworkStatus = _streaming ? "已连接" : "未串流",
            };

            return new StateSnapshot
            {
                Streaming = _streaming,
                ElapsedSeconds = elapsed,
                LastDurationSeconds = _lastDurationSeconds,
                SunshineRunning = sunshineRunning,
                LogOk = _watcher.IsAvailable,
                LogPath = _watcher.ResolvedPath ?? "",
                Config = cfg,
                Devices = devDtos,
                PcDeviceName = pcName,
                HelperDeviceName = helperName,
                HelperDeviceId = helperId,
                AppliedAudioMode = _appliedAudioMode,
                AppliedScreenOff = _screenOffApplied,
                AppliedScreenMethod = _appliedScreenMethod,
                AppliedScreenCount = _appliedScreenCount,
                MonitorCount = _monitorCount,
                DdcSupported = _ddcSupported,
                Activity = _activity.Take(14).ToArray(),
                Version = typeof(HoshiService).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
                Notice = _notice,
                Testing = _testInProgress,
                CurrentDefaultId = _currentDefaultId,
                Microphones = _microphones.Select(d => new DeviceDto
                {
                    Id = d.Id,
                    Name = d.Name,
                    IsDefault = string.Equals(d.Id, _currentMicId, StringComparison.OrdinalIgnoreCase),
                }).ToArray(),
                KeyboardVisible = _keyboard.IsVisible,
                Resolutions = _resolutions.ToArray(),
                CurrentResolution = _currentResolution,
                Performance = perf,
                Sunshine = _sunshine.GetState(),
            };
        }
    }

    private void AddActivity(string text)
    {
        _activity.Insert(0, new ActivityItem(DateTime.Now.ToString("HH:mm:ss"), text));
        if (_activity.Count > 40) _activity.RemoveRange(40, _activity.Count - 40);
    }

    private void RaiseToast(string text, string kind)
    {
        try { ToastRequested?.Invoke(text, kind); } catch { }
    }

    private void RaiseState()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        try
        {
            lock (_gate)
            {
                if (_streaming)
                {
                    // Never leave the machine with the screen off / audio muted when quitting.
                    RestoreAudioState();
                    if (_screenOffApplied) WakeScreenCore();
                    RestoreResolutionIfNeeded();
                    _streaming = false;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("退出时恢复状态失败", ex);
        }
        _disposed = true;
        try { _keyboard.Dispose(); } catch { }
        try { _watcher.Dispose(); } catch { }
        try { _tickTimer.Dispose(); } catch { }
        try { _sunshine.Dispose(); } catch { }
    }
}
