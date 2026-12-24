using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;

namespace HoshiOto.Services;

/// <summary>
/// Custom glassy on-screen keyboard (KeyboardForm + WebView2) with:
///  - auto show when an editable text control receives focus (while enabled),
///  - auto hide on physical keyboard input / mouse click outside the keyboard,
///  - manual show / hide; once dismissed while the same input stays focused it will NOT pop again
///    until the focus changes or the user clicks into an input again.
/// </summary>
public sealed class OnScreenKeyboardService : IDisposable
{
    private readonly object _gate = new();
    private readonly object _uiGate = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _pollThread;
    private Thread? _uiThread;
    private KeyboardForm? _form;
    private IntPtr _formHandle;
    private ManualResetEventSlim? _uiReady;
    private PhysicalInputMonitor? _monitor;
    private bool _disposed;
    private bool _enabled;
    private bool _visible;
    private bool _streaming;
    private string _theme = "white";
    private bool _shownAuto;
    private bool _manualShow;
    private string _lastTextKey = "";
    private string _suppressedKey = "";
    private string _lastError = "";

    public event Action<bool>? VisibilityChanged;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
    }

    public bool IsVisible
    {
        get { lock (_gate) return _visible; }
    }

    public void Start()
    {
        if (_disposed) return;
        try
        {
            _monitor = new PhysicalInputMonitor();
            _monitor.KeyDown += OnPhysicalKeyDown;
            _monitor.MouseDown += OnPhysicalMouseDown;
            _monitor.MouseWheel += OnPhysicalMouseWheel;
            _monitor.Start();
        }
        catch (Exception ex)
        {
            AppLog.Warn("启动物理输入监听失败: " + ex.Message);
        }

        _pollThread = new Thread(PollLoop) { IsBackground = true, Name = "HoshiOto.KeyboardFocus" };
        _pollThread.Start();
    }

    public void SetEnabled(bool enabled)
    {
        bool hide = false;
        lock (_gate)
        {
            if (_disposed) return;
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (!enabled)
            {
                if (_lastTextKey.Length > 0) _suppressedKey = _lastTextKey;
                if (_visible) { _visible = false; _shownAuto = false; _manualShow = false; hide = true; }
            }
            else
            {
                _suppressedKey = "";
            }
        }
        if (hide) HideOnUi();
        if (hide) RaiseVisibility(false);
    }

    /// <summary>串流期间禁用键盘窗口拖动（由 HoshiService 的会话状态驱动）。</summary>
    public void SetStreaming(bool streaming)
    {
        lock (_gate) _streaming = streaming;
        PostToUi(f => f.SetDragEnabled(!streaming));
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("white" or "cream" or "mint" or "glass")) return;
        lock (_gate) _theme = theme;
        PostToUi(f => f.SetTheme(theme));
    }

    /// <summary>Manual show (does not require a focused text box).</summary>
    public bool Show()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return false;
            changed = !_visible;
            _visible = true;
            _shownAuto = false;
            _manualShow = true;
            _suppressedKey = "";
        }
        EnsureUiThread();
        PostToUi(f => f.ShowKeyboard());
        if (changed) RaiseVisibility(true);
        return true;
    }

    /// <summary>Manual hide. While the currently focused text field stays focused, auto-show is suppressed.</summary>
    public void Hide()
    {
        bool changed;
        lock (_gate)
        {
            if (_lastTextKey.Length > 0) _suppressedKey = _lastTextKey;
            changed = _visible;
            _visible = false;
            _shownAuto = false;
            _manualShow = false;
        }
        if (changed)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
    }

    private void HideOnUi()
    {
        PostToUi(f => f.HideKeyboard());
    }

    private void RaiseVisibility(bool visible)
    {
        try { VisibilityChanged?.Invoke(visible); } catch { }
    }

    // ------------------------------------------------------------------
    //  UI thread hosting the KeyboardForm (STA)
    // ------------------------------------------------------------------
    private void EnsureUiThread()
    {
        lock (_uiGate)
        {
            if (_uiThread != null || _disposed) return;
            var ready = new ManualResetEventSlim(false);
            _uiReady = ready;
            var t = new Thread(() => UiThreadProc(ready))
            {
                IsBackground = true,
                Name = "HoshiOto.KeyboardUI",
            };
            try { t.SetApartmentState(ApartmentState.STA); } catch { }
            _uiThread = t;
            t.Start();
            ready.Wait(5000);
        }
    }

    private void UiThreadProc(ManualResetEventSlim ready)
    {
        KeyboardForm? form = null;
        try
        {
            try { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); } catch { }
            form = new KeyboardForm();
            IntPtr h = form.Handle; // create the win32 window up front
            lock (_gate) _formHandle = h;
            _form = form;
            form.SetDragEnabled(!_streaming);
            form.SetTheme(_theme);
            form.KeyToken += OnKeyTokenFromUi;
            form.HideRequested += OnHideRequestedFromUi;
            ready.Set();
            try { form.BeginInvoke(new Action(() => form.BeginInit())); } catch { }
            Application.Run();
        }
        catch (Exception ex)
        {
            AppLog.Error("屏幕键盘 UI 线程异常", ex);
            ready.Set();
        }
        finally
        {
            try { if (form != null && !form.IsDisposed) form.Dispose(); } catch { }
            _form = null;
            lock (_gate) _formHandle = IntPtr.Zero;
        }
    }

    private void PostToUi(Action<KeyboardForm> action)
    {
        try
        {
            var form = _form;
            if (form == null || form.IsDisposed) return;
            form.BeginInvoke(new Action(() =>
            {
                try { if (!form.IsDisposed) action(form); }
                catch (Exception ex) { AppLog.Warn("屏幕键盘 UI 操作失败: " + ex.Message); }
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("提交屏幕键盘 UI 操作失败: " + ex.Message);
        }
    }

    private void OnHideRequestedFromUi()
    {
        // Toolbar close / collapse button: hide and suppress re-show for the current focus.
        bool changed;
        lock (_gate)
        {
            if (_lastTextKey.Length > 0) _suppressedKey = _lastTextKey;
            changed = _visible;
            _visible = false;
            _shownAuto = false;
            _manualShow = false;
        }
        if (changed)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
    }

    private void OnKeyTokenFromUi(string token)
    {
        try
        {
            // 中文拼音：字母 / 数字用虚拟键发送，让当前系统输入法（微软拼音等）接管组合与候选。
            // 英文布局时继续用 Unicode 直输，不受输入法影响。
            if (token.Length == 1 &&
                ((token[0] >= 'a' && token[0] <= 'z') || (token[0] >= '0' && token[0] <= '9')) &&
                IsChineseInputLayoutActive())
            {
                if (InputSender.SendAsciiVirtual(token[0])) return;
            }
            if (token == " " && IsChineseInputLayoutActive())
            {
                // 让拼音输入法用空格选择第一个候选词；英文布局仍走 Unicode 直输。
                InputSender.SendVirtualKey(0x20);
                return;
            }
            InputSender.SendToken(token);
        }
        catch (Exception ex) { AppLog.Warn("屏幕键盘发送按键失败: " + ex.Message); }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    private static bool IsChineseInputLayoutActive()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            uint tid = GetWindowThreadProcessId(fg, out pid);
            long hkl = GetKeyboardLayout(tid).ToInt64();
            int langId = (int)(hkl & 0xFFFF);
            return langId == 0x0804 || langId == 0x0404 || langId == 0x0C04 || langId == 0x1004;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    //  Physical input hooks (keyboard / mouse)
    // ------------------------------------------------------------------
    private void OnPhysicalKeyDown()
    {
        bool changed = false;
        lock (_gate)
        {
            if (_disposed) return;
            // Stop auto re-showing while the same field remains focused.
            if (_lastTextKey.Length > 0) _suppressedKey = _lastTextKey;
            if (_visible) { _visible = false; _shownAuto = false; _manualShow = false; changed = true; }
        }
        if (changed)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
    }

    private void OnPhysicalMouseDown(int x, int y)
    {
        if (IsPointOnKeyboard(x, y)) return;
        bool changed = false;
        lock (_gate)
        {
            if (_disposed) return;
            // A physical click outside the keyboard: hide it, then let the next poll decide whether the
            // click landed in a text field (in which case the keyboard will come back for that field).
            _suppressedKey = "";
            _lastTextKey = "";
            if (_visible) { _visible = false; _shownAuto = false; _manualShow = false; changed = true; }
        }
        if (changed)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
    }

    private void OnPhysicalMouseWheel(int x, int y)
    {
        if (IsPointOnKeyboard(x, y)) return;
        bool changed = false;
        lock (_gate)
        {
            if (_disposed) return;
            if (_lastTextKey.Length > 0) _suppressedKey = _lastTextKey;
            if (_visible) { _visible = false; _shownAuto = false; _manualShow = false; changed = true; }
        }
        if (changed)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    private const uint GA_ROOT = 2;

    private bool IsPointOnKeyboard(int x, int y)
    {
        try
        {
            IntPtr formH;
            lock (_gate) formH = _formHandle;
            if (formH == IntPtr.Zero) return false;
            IntPtr hwnd = WindowFromPoint(new POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            return root == formH;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    //  Focus polling
    // ------------------------------------------------------------------
    private void PollLoop()
    {
        while (!_stop.Wait(180))
        {
            try
            {
                bool need;
                lock (_gate) need = !_disposed && (_enabled || _visible);
                if (!need) continue;
                PollOnce();
            }
            catch (Exception ex)
            {
                var m = ex.GetType().Name + ": " + ex.Message;
                if (m != _lastError)
                {
                    _lastError = m;
                    AppLog.Warn("屏幕键盘焦点检测异常: " + m);
                }
            }
        }
    }

    private void PollOnce()
    {
        bool text = TryGetFocusedTextInput(out string key);
        bool show = false, hide = false;

        lock (_gate)
        {
            if (_disposed) return;
            if (_visible)
            {
                if (text)
                {
                    _lastTextKey = key;
                }
                else
                {
                    _lastTextKey = "";
                    if (!_manualShow)
                    {
                        _visible = false;
                        _shownAuto = false;
                        hide = true;
                    }
                }
            }
            else if (text)
            {
                if (key != _lastTextKey)
                {
                    // Focus moved to a different text input: a fresh automatic show is allowed.
                    _lastTextKey = key;
                    _suppressedKey = "";
                    if (_enabled)
                    {
                        _visible = true;
                        _shownAuto = true;
                        _manualShow = false;
                        show = true;
                    }
                }
                else if (_enabled && _suppressedKey != key)
                {
                    _visible = true;
                    _shownAuto = true;
                    _manualShow = false;
                    show = true;
                }
            }
            else
            {
                _lastTextKey = "";
            }
        }

        if (hide)
        {
            HideOnUi();
            RaiseVisibility(false);
        }
        if (show)
        {
            EnsureUiThread();
            PostToUi(f => f.ShowKeyboard());
            RaiseVisibility(true);
        }
    }

    /// <summary>UIAutomation: is the globally focused control a writable, keyboard-focusable text input?</summary>
    private static bool TryGetFocusedTextInput(out string key)
    {
        key = "";
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return false;

            var ct = el.Current.ControlType;
            bool textLike = ct == ControlType.Edit || ct == ControlType.Document || ct == ControlType.ComboBox;
            if (!textLike) return false;

            try
            {
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out object p))
                {
                    var vp = (ValuePattern)p;
                    if (vp.Current.IsReadOnly) return false;
                }
                else if (ct == ControlType.Document)
                {
                    return false;
                }
            }
            catch { }

            try
            {
                if (!el.Current.IsKeyboardFocusable) return false;
            }
            catch { }

            try
            {
                var rid = el.GetRuntimeId();
                if (rid != null && rid.Length > 0) key = string.Join(".", rid);
            }
            catch { }
            if (key.Length == 0)
            {
                try
                {
                    key = el.Current.ProcessId + "|" + el.Current.ControlType.ProgrammaticName + "|" +
                          el.Current.AutomationId + "|" + el.Current.ClassName + "|" +
                          el.Current.BoundingRectangle.ToString();
                }
                catch { key = ""; }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        _visible = false;
        try { _stop.Set(); } catch { }
        try { _pollThread?.Join(600); } catch { }
        try { _monitor?.Dispose(); } catch { }
        try
        {
            var form = _form;
            if (form != null && !form.IsDisposed)
            {
                form.BeginInvoke(new Action(() =>
                {
                    try { form.HideKeyboard(); } catch { }
                    try { Application.ExitThread(); } catch { }
                }));
            }
            _uiThread?.Join(1600);
        }
        catch { }
        try { _stop.Dispose(); } catch { }
    }
}
