using System.Runtime.InteropServices;

namespace HoshiOto.Services;

/// <summary>
/// Turning monitors off/on through DDC/CI (VCP 0xD6 power mode) and the
/// Windows SC_MONITORPOWER system command.
/// </summary>
public sealed class DisplayPowerService
{
    public sealed class MonitorEntry
    {
        public string DeviceName { get; set; } = "";
        public bool Primary { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool DdcSupported { get; set; }
        public uint PowerMode { get; set; }
    }

    /// <summary>Window handle used as the target for WM_SYSCOMMAND / SC_MONITORPOWER.</summary>
    public IntPtr HostHandle { get; set; }

    private readonly object _gate = new();

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    // Note the field order: hPhysicalMonitor first, then the description string.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint num);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint num, [Out] PHYSICAL_MONITOR[] arr);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, out uint type, out uint current, out uint maximum);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitors(uint num, [In] PHYSICAL_MONITOR[] arr);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extraInfo);

    private const uint WM_SYSCOMMAND = 0x0112;
    private const int SC_MONITORPOWER = 0xF170;
    private const byte VCP_POWER_MODE = 0xD6;

    private static PHYSICAL_MONITOR[]? OpenPhysicalMonitors(IntPtr hMonitor)
    {
        try
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0) return null;
            var arr = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, arr)) return null;
            return arr;
        }
        catch
        {
            return null;
        }
    }

    private static void ReleasePhysicalMonitors(PHYSICAL_MONITOR[]? arr)
    {
        if (arr == null) return;
        try { DestroyPhysicalMonitors((uint)arr.Length, arr); } catch { }
    }

    private static bool TryReadPowerState(IntPtr hMonitor, out uint current)
    {
        current = 0;
        var arr = OpenPhysicalMonitors(hMonitor);
        if (arr == null) return false;
        try
        {
            bool any = false;
            foreach (var pm in arr)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero) continue;
                if (GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, VCP_POWER_MODE, out _, out uint cur, out _))
                {
                    current = cur;
                    any = true;
                }
            }
            return any;
        }
        finally
        {
            ReleasePhysicalMonitors(arr);
        }
    }

    /// <summary>Enumerates monitors (including a read-only DDC power-mode query).</summary>
    public List<MonitorEntry> GetMonitors()
    {
        var list = new List<MonitorEntry>();
        MonitorEnumProc cb = (IntPtr hm, IntPtr hdc, ref RECT rc, IntPtr data) =>
        {
            try
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hm, ref mi))
                {
                    var entry = new MonitorEntry
                    {
                        DeviceName = mi.szDevice ?? "",
                        Primary = (mi.dwFlags & 1) != 0,
                        Width = rc.Right - rc.Left,
                        Height = rc.Bottom - rc.Top,
                    };
                    entry.DdcSupported = TryReadPowerState(hm, out uint cur);
                    entry.PowerMode = cur;
                    list.Add(entry);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("枚举显示器失败: " + ex.Message);
            }
            return true;
        };
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLog.Error("EnumDisplayMonitors 异常", ex);
        }
        return list;
    }

    /// <summary>Send the given DDC power mode to every physical monitor. Returns success count.</summary>
    private int DdcSetPower(uint value)
    {
        int success = 0;
        MonitorEnumProc cb = (IntPtr hm, IntPtr hdc, ref RECT rc, IntPtr data) =>
        {
            var arr = OpenPhysicalMonitors(hm);
            if (arr == null) return true;
            try
            {
                foreach (var pm in arr)
                {
                    if (pm.hPhysicalMonitor == IntPtr.Zero) continue;
                    if (SetVCPFeature(pm.hPhysicalMonitor, VCP_POWER_MODE, value))
                    {
                        success++;
                    }
                    else
                    {
                        AppLog.Warn($"SetVCPFeature(0xD6,{value}) 失败: {Marshal.GetLastWin32Error()}");
                    }
                }
            }
            finally
            {
                ReleasePhysicalMonitors(arr);
            }
            return true;
        };
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLog.Error("DDC 电源设置异常", ex);
        }
        return success;
    }

    /// <summary>
    /// Turn monitors off with the configured method.
    /// used = "ddc" or "system", count = number of monitors turned off via DDC (0 for system).
    /// </summary>
    public (bool ok, string used, int count, string message) TurnOff(string method, bool ddcFallback)
    {
        lock (_gate)
        {
            if (method == "system")
            {
                bool ok = SystemPower(2);
                return ok
                    ? (true, "system", 0, "已通过系统息屏指令关闭显示器")
                    : (false, "", 0, "无法发送系统息屏指令");
            }

            int count = DdcSetPower(4);
            if (count > 0)
            {
                return (true, "ddc", count, $"已通过 DDC/CI 关闭 {count} 台显示器");
            }

            if (ddcFallback)
            {
                if (SystemPower(2))
                    return (true, "system", 0, "DDC/CI 不可用，已改用系统息屏");
            }

            return (false, "", 0, "DDC/CI 息屏失败：显示器不支持或没有响应");
        }
    }

    /// <summary>Wake displays that were turned off with the given method.</summary>
    public bool Wake(string usedMethod)
    {
        lock (_gate)
        {
            bool ok = false;
            if (usedMethod == "system")
            {
                ok = SystemPower(-1);
            }
            else // ddc (also when unknown)
            {
                int count = DdcSetPower(1);
                ok = count > 0;
                // As a gentle fallback for monitors that ignore DDC wake.
                SystemPower(-1);
            }

            // Any input wakes a display that Windows put to sleep via SC_MONITORPOWER.
            try
            {
                mouse_event(0x0001, 1, 0, 0, UIntPtr.Zero);
                mouse_event(0x0001, -1, 0, 0, UIntPtr.Zero);
            }
            catch { }

            return ok;
        }
    }

    public bool SystemPower(int lParam)
    {
        if (HostHandle == IntPtr.Zero)
        {
            AppLog.Warn("SystemPower: HostHandle 尚未就绪");
            return false;
        }
        try
        {
            SendMessage(HostHandle, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)lParam);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("SystemPower 发送失败", ex);
            return false;
        }
    }
}
