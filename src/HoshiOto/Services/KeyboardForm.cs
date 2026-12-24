using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace HoshiOto.Services;

/// <summary>
/// A small, always-on-top, never-activated window that hosts the custom glassy
/// on-screen keyboard page (wwwroot/keyboard.html).
/// </summary>
public sealed class KeyboardForm : Form
{
    private const double DesignW = 840.0;
    private const double DesignH = 342.0;

    private readonly WebView2 _web;
    private bool _webReady;
    private bool _initStarted;
    private bool _wantVisible;
    private bool _shown;
    private bool _customPosition;
    private double _dragAccumX;
    private double _dragAccumY;
    private System.Windows.Forms.Timer? _dragTimer;
    private bool _draggingDrag;
    private bool _dragMouse;
    private int _dragTicks;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private Point _dragStartLocation;
    private bool _dragEnabled;
    private string _theme = "white";
    private bool _clipboardListenerAdded;
    private readonly List<string> _clipHistory = new();
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int WM_EXITSIZEMOVE = 0x0232;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    /// <summary>Key token (character or __backspace__ / __enter__ / __lang__ …).</summary>
    public event Action<string>? KeyToken;
    public event Action? HideRequested;
    public event Action<bool>? WindowVisibilityChanged;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KPOINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out KPOINT point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public KeyboardForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0xF2, 0xF3, 0xF6);
        KeyPreview = false;
        DoubleBuffered = true;
        MaximizeBox = false;
        MinimizeBox = false;
        Text = "星音·逸 · 屏幕键盘";
        TabStop = false;

        _web = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(0xF2, 0xF3, 0xF6),
            AllowExternalDrop = false,
            TabStop = false,
        };
        Controls.Add(_web);

        Load += async (_, _) => await InitAsync();
        VisibleChanged += (_, _) =>
        {
            if (_shown != Visible)
            {
                _shown = Visible;
                try { WindowVisibilityChanged?.Invoke(_shown); } catch { }
            }
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)3; // MA_NOACTIVATE
            return;
        }
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            try { ReadClipboardText(); } catch { }
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_EXITSIZEMOVE)
        {
            // A native drag from the toolbar has finished: remember this position for future shows.
            _customPosition = true;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, sizeof(int));
        }
        catch { }
        try
        {
            _clipboardListenerAdded = AddClipboardFormatListener(Handle);
            if (_clipboardListenerAdded) ReadClipboardText();
        }
        catch { }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_clipboardListenerAdded)
        {
            try { RemoveClipboardFormatListener(Handle); } catch { }
            _clipboardListenerAdded = false;
        }
        base.OnHandleDestroyed(e);
    }

    private async Task InitAsync()
    {
        if (_initStarted) return;
        _initStarted = true;
        try
        {
            var uiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
            if (!File.Exists(Path.Combine(uiDir, "keyboard.html")))
            {
                AppLog.Error("找不到屏幕键盘界面文件 keyboard.html: " + uiDir);
                return;
            }
            Directory.CreateDirectory(AppPaths.WebViewDir);
            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDir);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.SetVirtualHostNameToFolderMapping("hoshioto.local", uiDir, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessage;
            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess)
                {
                    _webReady = true;
                    PushClipboardHistory();
                    PushDragEnabled();
                    PushTheme();
                    if (_wantVisible) ShowNow();
                }
                else
                {
                    AppLog.Warn("屏幕键盘页面导航失败: " + args.WebErrorStatus);
                }
            };
            core.Navigate("https://hoshioto.local/keyboard.html");
        }
        catch (Exception ex)
        {
            AppLog.Error("初始化屏幕键盘失败", ex);
        }
    }

    /// <summary>Starts loading the keyboard page without showing the window (called on the keyboard UI thread).</summary>
    public void BeginInit()
    {
        _ = InitAsync();
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString() ?? "";
            if (type == "key" && root.TryGetProperty("key", out var keyEl))
            {
                var key = keyEl.GetString() ?? "";
                if (key.Length > 0) KeyToken?.Invoke(key);
            }
            else if (type == "hide")
            {
                HideRequested?.Invoke();
            }
            else if (type == "dragStart")
            {
                // Dragging is allowed at all times, including while streaming.
                bool mouse = root.TryGetProperty("mouse", out var mouseEl) && mouseEl.ValueKind == JsonValueKind.True;
                BeginDrag(mouse);
            }
            else if (type == "dragMove" && root.TryGetProperty("dx", out var dxEl) &&
                     root.TryGetProperty("dy", out var dyEl))
            {
                // Mouse dragging follows the real cursor on an 8 ms timer; other pointer types use deltas.
                if (!_dragMouse) MoveKeyboardBy(dxEl.GetDouble(), dyEl.GetDouble());
            }
            else if (type == "dragEnd")
            {
                EndDrag();
            }
            else if (type == "paste" && root.TryGetProperty("text", out var textEl))
            {
                var text = textEl.GetString() ?? "";
                if (text.Length > 0)
                {
                    try { InputSender.SendText(text); }
                    catch (Exception ex) { AppLog.Warn("粘贴剪贴板内容失败: " + ex.Message); }
                }
            }
            else if (type == "clearClipboard")
            {
                _clipHistory.Clear();
                PushClipboardHistory();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("屏幕键盘消息处理失败: " + ex.Message);
        }
    }

    /// <summary>Must be called on this form's UI thread.</summary>
    public void ShowKeyboard()
    {
        _wantVisible = true;
        if (IsDisposed) return;
        if (!_webReady)
        {
            if (!_initStarted) _ = InitAsync();
            return;
        }
        ShowNow();
    }

    private void ShowNow()
    {
        if (IsDisposed || !_webReady) return;
        try
        {
            IntPtr previousForeground = GetForegroundWindow();
            if (!_customPosition) PositionWindow();
            bool wasVisible = Visible;
            if (!Visible) Show();
            TopMost = true;
            PushDragEnabled();
            PushTheme();
            // Caps/Shift and layout reset only when the keyboard is re-opened after being hidden.
            if (!wasVisible) PushResetState();
            // A WS_EX_NOACTIVATE tool window should not take focus, but Form.Show can still
            // make it the foreground window in some cases. Give focus back to where it was.
            if (previousForeground != IntPtr.Zero && previousForeground != Handle)
            {
                try { SetForegroundWindow(previousForeground); } catch { }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("显示屏幕键盘失败: " + ex.Message);
        }
    }

    /// <summary>Must be called on this form's UI thread.</summary>
    public void HideKeyboard()
    {
        _wantVisible = false;
        try { if (Visible) Hide(); } catch { }
    }

    private void PositionWindow()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            Screen scr = fg != IntPtr.Zero ? Screen.FromHandle(fg) : Screen.PrimaryScreen ?? Screen.FromControl(this);
            Rectangle wa = scr.WorkingArea;
            int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
            double scale = dpi / 96.0;
            int w = (int)Math.Round(DesignW * scale);
            int h = (int)Math.Round(DesignH * scale);
            int x = wa.Left + (wa.Width - w) / 2;
            int y = wa.Bottom - h - (int)Math.Round(16 * scale);
            Bounds = new Rectangle(x, y, w, h);
        }
        catch (Exception ex)
        {
            AppLog.Warn("屏幕键盘定位失败: " + ex.Message);
        }
    }

    /// <summary>串流期间键盘不可拖动；状态通过 Web 消息同步给键盘页的独立拖动按钮。</summary>
    public void SetDragEnabled(bool enabled)
    {
        _dragEnabled = enabled;
        PushDragEnabled();
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("white" or "cream" or "mint" or "glass")) return;
        _theme = theme;
        PushTheme();
    }

    private void PushTheme()
    {
        if (!_webReady) return;
        try
        {
            var json = JsonSerializer.Serialize(new { type = "theme", theme = _theme });
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }

    private void PushResetState()
    {
        if (!_webReady) return;
        try { _web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"reset\"}"); }
        catch { }
    }

    private void PushDragEnabled()
    {
        if (!_webReady) return;
        try
        {
            var json = JsonSerializer.Serialize(new { type = "dragEnabled", enabled = _dragEnabled });
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }

    // ------------------------------------------------------------------
    //  Clipboard history (memory-only for this session; no secrets written to disk)
    // ------------------------------------------------------------------
    private void ReadClipboardText()
    {
        try
        {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return;
            var text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 50000) text = text.Substring(0, 50000);
            int idx = _clipHistory.FindIndex(x => x == text);
            if (idx == 0) return;
            if (idx > 0) _clipHistory.RemoveAt(idx);
            _clipHistory.Insert(0, text);
            while (_clipHistory.Count > 20) _clipHistory.RemoveAt(_clipHistory.Count - 1);
            PushClipboardHistory();
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取剪贴板失败: " + ex.Message);
        }
    }

    private void PushClipboardHistory()
    {
        if (!_webReady) return;
        try
        {
            var json = JsonSerializer.Serialize(new { type = "clipboardHistory", items = _clipHistory.ToArray() });
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }

    private void BeginNativeDrag()
    {
        try
        {
            IntPtr previousForeground = GetForegroundWindow();
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            if (previousForeground != IntPtr.Zero && previousForeground != Handle)
            {
                try { SetForegroundWindow(previousForeground); } catch { }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("拖动屏幕键盘失败: " + ex.Message);
        }
    }

    private void BeginDrag(bool mouse)
    {
        _dragMouse = mouse;
        _draggingDrag = true;
        _dragTicks = 0;
        _customPosition = true;
        _dragAccumX = 0;
        _dragAccumY = 0;
        if (!mouse) return;
        if (GetCursorPos(out var p))
        {
            _dragStartCursorX = p.X;
            _dragStartCursorY = p.Y;
        }
        _dragStartLocation = Location;
        if (_dragTimer == null)
        {
            _dragTimer = new System.Windows.Forms.Timer { Interval = 8 };
            _dragTimer.Tick += (_, _) => OnDragTick();
        }
        _dragTimer.Start();
    }

    private void EndDrag()
    {
        _draggingDrag = false;
        _customPosition = true;
        try { _dragTimer?.Stop(); } catch { }
    }

    /// <summary>
    /// Mouse drags are tracked against the real cursor every 8 ms (absolute position, no accumulated drift),
    /// so the window stays attached to the pointer even while the pointer moves fast.
    /// </summary>
    private void OnDragTick()
    {
        if (!_draggingDrag) { try { _dragTimer?.Stop(); } catch { } return; }
        try
        {
            _dragTicks++;
            // Safety net if the page's pointerup was never delivered.
            if (_dragTicks > 2 && (GetAsyncKeyState(0x01) & 0x8000) == 0)
            {
                EndDrag();
                return;
            }
            if (!GetCursorPos(out var p)) return;
            int nx = _dragStartLocation.X + (p.X - _dragStartCursorX);
            int ny = _dragStartLocation.Y + (p.Y - _dragStartCursorY);
            var b = Bounds;
            var area = Screen.FromRectangle(b).WorkingArea;
            if (area.Width >= b.Width) nx = Math.Max(area.Left, Math.Min(nx, area.Right - b.Width));
            if (area.Height >= b.Height) ny = Math.Max(area.Top, Math.Min(ny, area.Bottom - b.Height));
            if (Location.X != nx || Location.Y != ny) Location = new Point(nx, ny);
        }
        catch (Exception ex)
        {
            AppLog.Warn("拖动屏幕键盘失败: " + ex.Message);
            EndDrag();
        }
    }

    /// <summary>Move the keyboard by CSS pixel deltas from pointer events (used for non-mouse/touch pointers).</summary>
    private void MoveKeyboardBy(double dxCss, double dyCss)
    {
        try
        {
            double scale = (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0;
            _dragAccumX += dxCss * scale;
            _dragAccumY += dyCss * scale;
            int mx = (int)Math.Truncate(_dragAccumX);
            int my = (int)Math.Truncate(_dragAccumY);
            if (mx == 0 && my == 0) return;
            _dragAccumX -= mx;
            _dragAccumY -= my;

            var b = Bounds;
            int nx = b.X + mx;
            int ny = b.Y + my;
            var area = Screen.FromRectangle(b).WorkingArea;
            if (area.Width >= b.Width) nx = Math.Max(area.Left, Math.Min(nx, area.Right - b.Width));
            if (area.Height >= b.Height) ny = Math.Max(area.Top, Math.Min(ny, area.Bottom - b.Height));
            if (nx != b.X || ny != b.Y)
            {
                Location = new Point(nx, ny);
                _customPosition = true;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("移动屏幕键盘失败: " + ex.Message);
        }
    }
}
