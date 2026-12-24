using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HoshiOto.Services;

/// <summary>
/// Enumerates and switches the primary display's resolution (and refresh rate) via
/// the Win32 display settings API. Changes are dynamic (not written to registry).
/// </summary>
public sealed class DisplayResolutionService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint CDS_TEST = 0x2;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    private readonly object _gate = new();

    private static string DeviceName
    {
        get
        {
            try { return Screen.PrimaryScreen?.DeviceName ?? ""; }
            catch { return ""; }
        }
    }

    private static DEVMODE NewDevMode()
    {
        var dm = new DEVMODE
        {
            dmDeviceName = "",
            dmFormName = "",
            dmSize = (short)Marshal.SizeOf<DEVMODE>(),
        };
        return dm;
    }

    private static bool TryGetCurrent(out DEVMODE dm)
    {
        dm = NewDevMode();
        string dev = DeviceName;
        if (string.IsNullOrEmpty(dev)) return false;
        try { return EnumDisplaySettingsW(dev, ENUM_CURRENT_SETTINGS, ref dm); }
        catch { return false; }
    }

    private static List<DEVMODE> EnumAllModes()
    {
        var list = new List<DEVMODE>();
        string dev = DeviceName;
        if (string.IsNullOrEmpty(dev)) return list;
        try
        {
            for (int i = 0; i < 4096; i++)
            {
                var dm = NewDevMode();
                if (!EnumDisplaySettingsW(dev, i, ref dm)) break;
                list.Add(dm);
            }
        }
        catch { }
        return list;
    }

    /// <summary>Current primary resolution as "WxH@freq" (or "" when unavailable).</summary>
    public string GetCurrentToken()
    {
        if (!TryGetCurrent(out var dm)) return "";
        return $"{dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency}";
    }

    public string GetCurrentLabel()
    {
        if (!TryGetCurrent(out var dm)) return "";
        return $"{dm.dmPelsWidth} × {dm.dmPelsHeight}";
    }

    /// <summary>Distinct W×H resolutions supported by the primary display, largest first.</summary>
    public List<string> GetResolutionOptions()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(int W, int H)>();
        foreach (var dm in EnumAllModes())
        {
            if (dm.dmBitsPerPel > 0 && dm.dmBitsPerPel < 32) continue;
            if (dm.dmPelsWidth <= 0 || dm.dmPelsHeight <= 0) continue;
            string k = $"{dm.dmPelsWidth}x{dm.dmPelsHeight}";
            if (set.Add(k)) list.Add((dm.dmPelsWidth, dm.dmPelsHeight));
        }
        list.Sort((a, b) =>
        {
            int c = b.W.CompareTo(a.W);
            return c != 0 ? c : b.H.CompareTo(a.H);
        });
        return list.Select(x => $"{x.W}x{x.H}").ToList();
    }

    /// <summary>Default streaming target when none chosen: 1920x1080 if available, else the current resolution.</summary>
    public string PickDefaultStreamResolution()
    {
        var options = GetResolutionOptions();
        var fhd = options.FirstOrDefault(o => o == "1920x1080");
        if (fhd != null) return fhd;
        if (TryGetCurrent(out var dm)) return $"{dm.dmPelsWidth}x{dm.dmPelsHeight}";
        return options.FirstOrDefault() ?? "";
    }

    private DEVMODE? FindBestMode(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        token = token.Trim();
        int at = token.IndexOf('@');
        string res = at >= 0 ? token.Substring(0, at) : token;
        int wantFreq = 0;
        if (at >= 0) int.TryParse(token.Substring(at + 1), out wantFreq);
        var parts = res.Split('x');
        if (parts.Length != 2) return null;
        if (!int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h)) return null;

        int currentFreq = 0;
        if (wantFreq <= 0 && TryGetCurrent(out var cur)) currentFreq = cur.dmDisplayFrequency;

        DEVMODE? exact = null;
        DEVMODE? currentFreqMatch = null;
        DEVMODE? best = null;
        foreach (var dm in EnumAllModes())
        {
            if (dm.dmPelsWidth != w || dm.dmPelsHeight != h) continue;
            if (dm.dmBitsPerPel > 0 && dm.dmBitsPerPel < 32) continue;
            if (wantFreq > 0 && dm.dmDisplayFrequency == wantFreq) { exact = dm; break; }
            if (currentFreq > 0 && dm.dmDisplayFrequency == currentFreq) currentFreqMatch = dm;
            if (best == null || dm.dmDisplayFrequency > best.Value.dmDisplayFrequency) best = dm;
        }
        if (wantFreq > 0) return exact ?? best;
        return currentFreqMatch ?? best;
    }

    /// <summary>Switch the primary display to the given "WxH" / "WxH@freq" token. Dynamic, not persisted.</summary>
    public (bool ok, string message) Apply(string token)
    {
        lock (_gate)
        {
            try
            {
                var dm = FindBestMode(token);
                if (dm == null) return (false, $"找不到可用显示模式：{token}");
                var mode = dm.Value;
                const int DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
                mode.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
                mode.dmDeviceName = "";
                mode.dmFormName = "";
                string dev = DeviceName;
                int test = ChangeDisplaySettingsExW(dev, ref mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
                if (test != DISP_CHANGE_SUCCESSFUL)
                    return (false, $"显示模式不可用（0x{test:X}）：{mode.dmPelsWidth}×{mode.dmPelsHeight}@{mode.dmDisplayFrequency}");
                int hr = ChangeDisplaySettingsExW(dev, ref mode, IntPtr.Zero, 0, IntPtr.Zero);
                if (hr != DISP_CHANGE_SUCCESSFUL)
                    return (false, $"切换分辨率失败（0x{hr:X}）");
                AppLog.Info($"分辨率已切换为 {mode.dmPelsWidth}×{mode.dmPelsHeight}@{mode.dmDisplayFrequency}");
                return (true, $"{mode.dmPelsWidth} × {mode.dmPelsHeight} @ {mode.dmDisplayFrequency}Hz");
            }
            catch (Exception ex)
            {
                AppLog.Error("切换分辨率异常", ex);
                return (false, "切换分辨率异常：" + ex.Message);
            }
        }
    }
}
