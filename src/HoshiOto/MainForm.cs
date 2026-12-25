using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using HoshiOto.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace HoshiOto;

public sealed class MainForm : Form
{
    private readonly HoshiService _service;
    private bool _startMinimized;
    private readonly bool _debug;
    private readonly WebView2 _web;
    private readonly bool _ownsService;

    private NotifyIcon? _tray;
    private ContextMenuStrip? _trayMenu;
    private ToolStripMenuItem? _audioMenu;
    private Icon? _appIcon;

    private bool _webReady;
    private bool _webInitializing;
    private bool _reallyExit;
    private bool _hiddenToTray;
    private bool? _lastStreaming;
    private int _stateScheduled;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;

    private const string UiHost = "hoshioto.local";
    private const string UiStartUrl = "https://hoshioto.local/index.html";
    private const double DesignWidth = 1600.0;
    private const double DesignHeight = 1000.0;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public MainForm(HoshiService service, bool startMinimized, bool debug)
    {
        _service = service;
        _startMinimized = startMinimized;
        _debug = debug;
        _ownsService = true;

        Text = "星音·逸";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0xF9, 0xF1, 0xEE);
        DoubleBuffered = true;
        KeyPreview = false;
        MinimizeBox = true;
        MaximizeBox = false;
        ShowInTaskbar = true;

        try
        {
            _appIcon = LoadEmbeddedIcon();
            Icon = _appIcon;
        }
        catch (Exception ex)
        {
            AppLog.Warn("加载图标失败: " + ex.Message);
        }

        _web = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(0xF9, 0xF1, 0xEE),
            AllowExternalDrop = false,
        };
        Controls.Add(_web);

        SetupInitialBounds();
        SetupTray();
        SetupIpc();

        _service.StateChanged += ScheduleState;
        _service.ToastRequested += OnToastRequested;

        Resize += (_, _) => UpdateZoom();
        DpiChanged += (_, _) => UpdateZoom();
        // Do not Hide() or set Opacity=0 here for startMinimized. WebView2 controller creation
        // fails with E_ABORT (0x80004004) when its parent window is hidden or layered during
        // initialization. Stay visible until NavigationCompleted, then HideToTray() is called.
        FormClosing += OnFormClosingHandler;
        FormClosed += (_, _) => Cleanup();
    }

    private void SetupIpc()
    {
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\HoshiOto_Show");
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\HoshiOto_Exit");
            var thread = new Thread(() =>
            {
                try
                {
                    var handles = new WaitHandle[] { _exitEvent, _showEvent };
                    while (!_reallyExit)
                    {
                        int idx = WaitHandle.WaitAny(handles);
                        if (idx == 0)
                        {
                            try { BeginInvoke(new Action(RequestExit)); } catch { }
                            break;
                        }
                        if (idx == 1)
                        {
                            try { BeginInvoke(new Action(ShowFromTray)); } catch { }
                        }
                    }
                }
                catch { }
            }) { IsBackground = true, Name = "HoshiOto IPC" };
            thread.Start();
        }
        catch (Exception ex)
        {
            AppLog.Warn("初始化 IPC 事件失败: " + ex.Message);
        }
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x0083;
        // Keep WS_THICKFRAME for native resize/snap, but let the client area cover the whole window.
        // Without this the non-client frame leaves a 7px light strip around every theme.
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private static Icon LoadEmbeddedIcon()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("HoshiOto.hoshioto.ico")
                           ?? throw new InvalidOperationException("找不到内嵌图标资源");
        return new Icon(stream);
    }

    private void SetupInitialBounds()
    {
        try
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
            int w = 1600;
            int h = 1000;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(w, h);
            MaximumSize = new Size(w, h);
            Bounds = new Rectangle(
                wa.Left + Math.Max(0, (wa.Width - w) / 2),
                wa.Top + Math.Max(0, (wa.Height - h) / 2),
                w, h);
        }
        catch
        {
            Bounds = new Rectangle(100, 100, 1600, 1000);
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _service.SetHostHandle(Handle);
        try { _service.Start(); }
        catch (Exception ex) { AppLog.Error("服务启动失败", ex); }
        _ = InitWebViewAsync();
    }

    private async Task InitWebViewAsync()
    {
        if (_webInitializing) return;
        _webInitializing = true;
        try
        {
            var uiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
            if (!File.Exists(Path.Combine(uiDir, "index.html")))
            {
                throw new FileNotFoundException("找不到界面文件 (wwwroot/index.html)", Path.Combine(uiDir, "index.html"));
            }

            Directory.CreateDirectory(AppPaths.WebViewDir);
            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDir);
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = _debug;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsWebMessageEnabled = true;

            core.SetVirtualHostNameToFolderMapping(UiHost, uiDir, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith("https://" + UiHost + "/", StringComparison.OrdinalIgnoreCase))
                    args.Cancel = true;
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess)
                {
                    _webReady = true;
                    UpdateZoom();
                    SendState();
                    if (_startMinimized)
                    {
                        _startMinimized = false;
                        HideToTray(showBalloon: false);
                    }
                }
                else
                {
                    AppLog.Error("WebView 导航失败: " + args.WebErrorStatus);
                    if (_startMinimized)
                    {
                        _startMinimized = false;
                        ShowInTaskbar = true;
                        if (!Visible) Show();
                    }
                }
            };
            core.NewWindowRequested += (_, args) => { args.Handled = true; };

            core.Navigate(UiStartUrl);
        }
        catch (Exception ex)
        {
            AppLog.Error("初始化 WebView2 失败", ex);
            _startMinimized = false;
            try
            {
                ShowInTaskbar = true;
                if (!Visible) Show();
            }
            catch { }
            MessageBox.Show("界面初始化失败：\n" + ex.Message, "星音·逸",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            // Do not keep a half-initialized instance alive: it would hold the single-instance
            // mutex and swallow the next manual launch. Closing lets the retry start fresh.
            _reallyExit = true;
            Close();
        }
        finally
        {
            _webInitializing = false;
        }
    }

    // ------------------------------------------------------------------
    //  Zoom-to-fit: layout is designed at 1600 x 1000 CSS px and scaled.
    // ------------------------------------------------------------------
    private void UpdateZoom()
    {
        if (!_webReady || _web.CoreWebView2 == null || IsDisposed) return;
        try
        {
            int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
            double baseW = _web.ClientSize.Width * 96.0 / dpi;
            double baseH = _web.ClientSize.Height * 96.0 / dpi;
            if (baseW < 100 || baseH < 100) return;
            double z = Math.Min(baseW / DesignWidth, baseH / DesignHeight);
            z = Math.Clamp(z, 0.45, 3.0);
            if (Math.Abs(_web.ZoomFactor - z) > 0.002)
                _web.ZoomFactor = z;
        }
        catch (Exception ex)
        {
            AppLog.Warn("缩放计算失败: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------
    //  Web <-> C# bridge
    // ------------------------------------------------------------------
    private void ScheduleState()
    {
        if (_hiddenToTray && !IsDisposed)
        {
            // Still update the page (it may be hidden); cheap.
        }
        if (Interlocked.Exchange(ref _stateScheduled, 1) == 1) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _stateScheduled, 0);
                if (IsDisposed) return;
                SendState();
            }));
        }
        catch
        {
            Interlocked.Exchange(ref _stateScheduled, 0);
        }
    }

    private void PostJson(object message)
    {
        if (!_webReady || _web.CoreWebView2 == null) return;
        try
        {
            var json = JsonSerializer.Serialize(message, ConfigStore.JsonOptions);
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            AppLog.Warn("发送消息到界面失败: " + ex.Message);
        }
    }

    private void SendState()
    {
        if (!_webReady) return;
        var snap = _service.GetSnapshot();
        PostJson(new { type = "state", state = snap });

        if (_lastStreaming.HasValue && _lastStreaming.Value != snap.Streaming)
        {
            if (snap.Config.Notifications && _tray != null)
            {
                try
                {
                    _tray.ShowBalloonTip(2200, "星音·逸",
                        snap.Streaming ? "串流已开始，星音会自动守护屏幕与声音。" : "串流已结束，屏幕与声音已恢复。",
                        ToolTipIcon.None);
                }
                catch { }
            }
        }
        _lastStreaming = snap.Streaming;
    }

    private void OnToastRequested(string text, string kind)
    {
        try
        {
            BeginInvoke(new Action(() => PostJson(new { type = "toast", text, kind })));
        }
        catch { }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("cmd", out var cmdEl)) return;
            var cmd = cmdEl.GetString() ?? "";
            var hasValue = root.TryGetProperty("value", out var valueEl);
            string Str() => hasValue && valueEl.ValueKind == JsonValueKind.String ? valueEl.GetString() ?? "" : "";
            bool Bool() => hasValue && valueEl.ValueKind == JsonValueKind.True;
            string ObjStr(JsonElement obj, string name) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var p) &&
                p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

            switch (cmd)
            {
                case "hello":
                    if (!_webReady) _webReady = true;
                    UpdateZoom();
                    SendState();
                    break;

                case "setAudioMode": _service.SetAudioMode(Str()); break;
                case "setPcDevice": _service.SetPcDevice(Str()); break;
                case "setHelperDevice": _service.SetHelperDevice(Str()); break;
                case "setAutoScreenOff": _service.SetAutoScreenOff(Bool()); break;
                case "setScreenMethod": _service.SetScreenMethod(Str()); break;
                case "setDdcFallback": _service.SetDdcFallback(Bool()); break;
                case "setMinimizeToTray": _service.SetMinimizeToTray(Bool()); break;
                case "setStartMinimized": _service.SetStartMinimized(Bool()); break;
                case "setAutoStart": _service.SetAutoStart(Bool()); break;
                case "setNotifications": _service.SetNotifications(Bool()); break;
                case "setScreenKeyboardAuto": _service.SetScreenKeyboardAuto(Bool()); break;
                case "setScreenKeyboardMode": _service.SetScreenKeyboardMode(Str()); break;
                case "setKeyboardTheme": _service.SetKeyboardTheme(Str()); break;
                case "setUiTheme": _service.SetUiTheme(Str()); break;
                case "setPerfVisible": _service.SetPerfVisible(Str()); break;
                case "toggleKeyboard": _service.ToggleScreenKeyboard(); break;
                case "setLockOnStreamEnd": _service.SetLockOnStreamEnd(Bool()); break;
                case "setResolutionSwitch": _service.SetResolutionSwitch(Bool()); break;
                case "setStreamResolution": _service.SetStreamResolution(Str()); break;
                case "setSteamBigPicture": _service.SetSteamBigPicture(Bool()); break;
                case "setPcMicrophone": _service.SetPcMicrophone(Str()); break;
                case "setStreamMicrophone": _service.SetStreamMicrophone(Str()); break;
                case "refreshDevices": _service.RefreshDevices(); break;
                case "clearActivity": _service.ClearActivity(); break;

                case "wakeScreen": _service.WakeNow(); break;
                case "testScreenOff": _ = _service.TestScreenOffAsync(); break;

                case "openSunshineFolder": OpenFolder(Path.GetDirectoryName(_service.GetSnapshot().LogPath) ?? ""); break;
                case "openConfigFolder": OpenFolder(AppPaths.RoamingDir); break;
                case "openLocalFolder": OpenFolder(AppPaths.LocalDir); break;
                case "openLogFile": OpenPath(AppPaths.LogFile); break;
                case "openAuthor":
                    try { Process.Start(new ProcessStartInfo { FileName = "https://space.bilibili.com/496646974", UseShellExecute = true }); }
                    catch (Exception ex) { AppLog.Warn("打开作者主页失败: " + ex.Message); }
                    break;

                case "sunshineRefresh": _ = _service.RefreshSunshineAsync(); break;
                case "sunshineInstallMsi": _ = _service.DeploySunshineMsiAsync(); break;
                case "sunshineInstallWinget": _ = _service.DeploySunshineWingetAsync(); break;
                case "openSunshineWeb":
                    try { Process.Start(new ProcessStartInfo { FileName = "https://localhost:47990", UseShellExecute = true }); }
                    catch (Exception ex) { AppLog.Warn("打开 Sunshine Web UI 失败: " + ex.Message); }
                    break;
                case "sunshineConfigLogin":
                    if (hasValue && valueEl.ValueKind == JsonValueKind.Object)
                        _ = _service.SunshineConfigLoginAsync(ObjStr(valueEl, "username"), ObjStr(valueEl, "password"));
                    break;
                case "sunshineConfigSave":
                    if (hasValue && valueEl.ValueKind == JsonValueKind.Object)
                    {
                        var changes = new Dictionary<string, string>();
                        if (valueEl.TryGetProperty("changes", out var chEl) && chEl.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var p in chEl.EnumerateObject())
                            {
                                changes[p.Name] = p.Value.ValueKind == JsonValueKind.String
                                    ? p.Value.GetString() ?? ""
                                    : p.Value.GetRawText();
                            }
                        }
                        _ = _service.SunshineConfigSaveAsync(ObjStr(valueEl, "username"), ObjStr(valueEl, "password"), changes);
                    }
                    break;
                case "sunshineRemember": _service.SetSunshineRemember(Bool()); break;
                case "sunshinePinRefresh": _ = _service.RefreshSunshinePairingsAsync(); break;
                case "sunshinePinSubmit":
                    if (hasValue && valueEl.ValueKind == JsonValueKind.Object)
                        _ = _service.SubmitSunshinePinAsync(ObjStr(valueEl, "pairingId"), ObjStr(valueEl, "pin"));
                    break;
                case "sunshinePinCancel": _ = _service.CancelSunshinePairingAsync(Str()); break;
                case "sunshineRepairPairings": _ = _service.RepairSunshineDuplicatePairingsAsync(); break;
                case "endStream": _ = _service.EndSunshineStreamAsync(); break;
                case "sunshineServiceRestart": _ = _service.ControlSunshineServiceAsync("restart"); break;
                case "sunshineServiceStop": _ = _service.ControlSunshineServiceAsync("stop"); break;
                case "sunshineServiceStart": _ = _service.ControlSunshineServiceAsync("start"); break;
                case "downloadMoonlightPc": OpenUrl("https://github.com/moonlight-stream/moonlight-qt/releases/download/v6.2.0/MoonlightSetup-6.2.0.exe"); break;
                case "downloadMoonlightPcPortable": OpenUrl("https://github.com/moonlight-stream/moonlight-qt/releases/download/v6.2.0/MoonlightPortable-x64-6.2.0.zip"); break;
                case "downloadMoonlightAndroid": OpenUrl("https://github.com/moonlight-stream/moonlight-android/releases/download/v12.2/app-nonRoot-release.apk"); break;
                case "openMoonlightAndroidPlay": OpenUrl("https://play.google.com/store/apps/details?id=com.limelight"); break;
                case "openMoonlightIos": OpenUrl("https://apps.apple.com/us/app/moonlight-game-streaming/id1000551566"); break;

                case "window.minimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "window.maximize":
                    ToggleMaximize();
                    break;
                case "window.close":
                    Close();
                    break;
                case "window.drag":
                    BeginNativeDrag();
                    break;
                case "window.resize":
                    BeginNativeResize(Str());
                    break;

                case "quit":
                    RequestExit();
                    break;

                default:
                    AppLog.Warn("未知的界面命令: " + cmd);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("处理界面消息失败", ex);
        }
    }

    // ------------------------------------------------------------------
    //  Window chrome helpers
    // ------------------------------------------------------------------
    private void BeginNativeDrag()
    {
        try
        {
            ReleaseCapture();
            SendMessage(Handle, 0x00A1 /* WM_NCLBUTTONDOWN */, (IntPtr)0x2 /* HTCAPTION */, IntPtr.Zero);
        }
        catch { }
    }

    private void BeginNativeResize(string dir)
    {
        // The window is fixed at 1600×1000; resizing is intentionally disabled.
    }

    private void ToggleMaximize()
    {
        // The window is fixed at 1600×1000; maximizing is intentionally disabled.
    }

    private void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            OnToastRequested("找不到文件夹：" + path, "error");
            return;
        }
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception ex) { OnToastRequested("无法打开文件夹：" + ex.Message, "error"); }
    }

    private void OpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            OnToastRequested("找不到文件：" + path, "error");
            return;
        }
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception ex) { OnToastRequested("无法打开文件：" + ex.Message, "error"); }
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) { OnToastRequested("无法打开下载链接：" + ex.Message, "error"); }
    }

    // ------------------------------------------------------------------
    //  Tray icon
    // ------------------------------------------------------------------
    private void SetupTray()
    {
        if (_appIcon == null) return;
        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("打开星音·逸", null, (_, _) => ShowFromTray());
        _trayMenu.Items.Add(new ToolStripSeparator());

        _audioMenu = new ToolStripMenuItem("音频去向");
        _audioMenu.DropDownItems.Add("同时", null, (_, _) => _service.SetAudioMode("both"));
        _audioMenu.DropDownItems.Add("仅电脑", null, (_, _) => _service.SetAudioMode("pc"));
        _audioMenu.DropDownItems.Add("仅串流设备", null, (_, _) => _service.SetAudioMode("stream"));
        _trayMenu.Items.Add(_audioMenu);

        _trayMenu.Items.Add("叫醒显示器", null, (_, _) => _service.WakeNow());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("退出星音·逸", null, (_, _) => RequestExit());
        _trayMenu.Opening += (_, _) =>
        {
            try
            {
                var mode = _service.GetConfigCopy().AudioMode;
                if (_audioMenu != null)
                {
                    ((ToolStripMenuItem)_audioMenu.DropDownItems[0]).Checked = mode == "both";
                    ((ToolStripMenuItem)_audioMenu.DropDownItems[1]).Checked = mode == "pc";
                    ((ToolStripMenuItem)_audioMenu.DropDownItems[2]).Checked = mode == "stream";
                }
            }
            catch { }
        };

        _tray = new NotifyIcon
        {
            Icon = _appIcon,
        Text = "星音·逸 · Sunshine 串流助手",
            Visible = true,
            ContextMenuStrip = _trayMenu,
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void HideToTray(bool showBalloon = true)
    {
        _hiddenToTray = true;
        ShowInTaskbar = false;
        Hide();
        if (showBalloon && _tray != null)
        {
            try
            {
                _tray.ShowBalloonTip(2200, "星音·逸", "已最小化到托盘，会在后台继续守护串流。", ToolTipIcon.None);
            }
            catch { }
        }
    }

    private void ShowFromTray()
    {
        try
        {
            _hiddenToTray = false;
            _startMinimized = false;
            ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            UpdateZoom();
            SendState();
        }
        catch (Exception ex)
        {
            AppLog.Warn("显示主窗口失败: " + ex.Message);
        }
    }

    private void RequestExit()
    {
        _reallyExit = true;
        try { if (_tray != null) _tray.Visible = false; } catch { }
        Close();
    }

    private void OnFormClosingHandler(object? sender, FormClosingEventArgs e)
    {
        if (_reallyExit) return;
        if (e.CloseReason == CloseReason.UserClosing && _service.GetConfigCopy().MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        _reallyExit = true;
    }

    private void Cleanup()
    {
        try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
        try { _service.StateChanged -= ScheduleState; _service.ToastRequested -= OnToastRequested; } catch { }
        if (_ownsService) { try { _service.Dispose(); } catch { } }
        try { _web.Dispose(); } catch { }
        try { _appIcon?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _exitEvent?.Dispose(); } catch { }
    }
}
