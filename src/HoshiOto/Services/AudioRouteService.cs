using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace HoshiOto.Services;

public sealed record AudioDeviceInfo(string Id, string Name);

/// <summary>
/// Core Audio helpers: enumerating render endpoints, reading/setting the default
/// playback endpoint (console + multimedia roles) and endpoint mute state.
/// </summary>
public sealed class AudioRouteService
{
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient
    {
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }

    private static IPolicyConfig CreatePolicy()
    {
        return (IPolicyConfig)new PolicyConfigClient();
    }

    public List<AudioDeviceInfo> GetActiveDevices(out string? defaultId)
        => GetActiveDevices(DataFlow.Render, out defaultId);

    public List<AudioDeviceInfo> GetActiveCaptureDevices(out string? defaultId)
        => GetActiveDevices(DataFlow.Capture, out defaultId);

    private List<AudioDeviceInfo> GetActiveDevices(DataFlow flow, out string? defaultId)
    {
        defaultId = null;
        var list = new List<AudioDeviceInfo>();
        try
        {
            using var en = new MMDeviceEnumerator();
            defaultId = TryGetDefault(en, flow, Role.Multimedia)?.ID;
            if (defaultId == null) defaultId = TryGetDefault(en, flow, Role.Console)?.ID;
            var col = en.EnumerateAudioEndPoints(flow, DeviceState.Active);
            foreach (MMDevice d in col)
            {
                try
                {
                    string name;
                    try { name = d.FriendlyName; } catch { name = d.ID; }
                    list.Add(new AudioDeviceInfo(d.ID, name));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("枚举音频设备失败: " + ex.Message);
                }
                finally
                {
                    try { d.Dispose(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("枚举音频设备异常", ex);
        }
        return list;
    }

    private static MMDevice? TryGetDefault(MMDeviceEnumerator en, DataFlow flow, Role role)
    {
        try
        {
            if (!en.HasDefaultAudioEndpoint(flow, role)) return null;
            return en.GetDefaultAudioEndpoint(flow, role);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns the IDs of the current default endpoints for console and multimedia roles.</summary>
    public (string? Console, string? Multimedia) GetDefaultIds()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var con = TryGetDefault(en, DataFlow.Render, Role.Console);
            using var mm = TryGetDefault(en, DataFlow.Render, Role.Multimedia);
            return (con?.ID, mm?.ID);
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取默认音频设备失败: " + ex.Message);
            return (null, null);
        }
    }

    public string? GetDefaultId()
    {
        var (_, mm) = GetDefaultIds();
        return mm;
    }

    public string? GetDefaultCaptureId()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var mm = TryGetDefault(en, DataFlow.Capture, Role.Multimedia);
            using var con = TryGetDefault(en, DataFlow.Capture, Role.Console);
            using var com = TryGetDefault(en, DataFlow.Capture, Role.Communications);
            return mm?.ID ?? con?.ID ?? com?.ID;
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取默认麦克风失败: " + ex.Message);
            return null;
        }
    }

    /// <summary>Set the default capture (microphone) endpoint for Console, Multimedia and Communications roles.</summary>
    public bool SetDefaultCapture(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return false;
        try
        {
            var policy = CreatePolicy();
            int hr0 = policy.SetDefaultEndpoint(deviceId, (int)Role.Console);
            int hr1 = policy.SetDefaultEndpoint(deviceId, (int)Role.Multimedia);
            int hr2 = policy.SetDefaultEndpoint(deviceId, (int)Role.Communications);
            bool ok = hr0 == 0 && hr1 == 0 && hr2 == 0;
            if (!ok) AppLog.Warn($"SetDefaultEndpoint(capture) 失败 console=0x{hr0:X8} mm=0x{hr1:X8} comms=0x{hr2:X8}");
            return ok;
        }
        catch (Exception ex)
        {
            AppLog.Error("切换默认麦克风失败", ex);
            return false;
        }
    }

    /// <summary>All three default capture (microphone) role endpoints.</summary>
    public (string? Console, string? Multimedia, string? Communications) GetDefaultCaptureIds()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var con = TryGetDefault(en, DataFlow.Capture, Role.Console);
            using var mm = TryGetDefault(en, DataFlow.Capture, Role.Multimedia);
            using var com = TryGetDefault(en, DataFlow.Capture, Role.Communications);
            return (con?.ID, mm?.ID, com?.ID);
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取默认麦克风角色失败: " + ex.Message);
            return (null, null, null);
        }
    }

    public bool RestoreCaptureDefaults(string? consoleId, string? multimediaId, string? communicationsId)
    {
        bool ok = true;
        try
        {
            var policy = CreatePolicy();
            if (!string.IsNullOrEmpty(consoleId) && policy.SetDefaultEndpoint(consoleId, (int)Role.Console) != 0) ok = false;
            if (!string.IsNullOrEmpty(multimediaId) && policy.SetDefaultEndpoint(multimediaId, (int)Role.Multimedia) != 0) ok = false;
            if (!string.IsNullOrEmpty(communicationsId) && policy.SetDefaultEndpoint(communicationsId, (int)Role.Communications) != 0) ok = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复默认麦克风失败", ex);
            ok = false;
        }
        return ok;
    }


    /// <summary>Set both Console and Multimedia default roles to the given render endpoint.</summary>
    public bool SetDefault(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return false;
        try
        {
            var policy = CreatePolicy();
            int hr0 = policy.SetDefaultEndpoint(deviceId, (int)Role.Console);
            int hr1 = policy.SetDefaultEndpoint(deviceId, (int)Role.Multimedia);
            bool ok = hr0 == 0 && hr1 == 0;
            if (!ok) AppLog.Warn($"SetDefaultEndpoint 失败 hrConsole=0x{hr0:X8} hrMultimedia=0x{hr1:X8}");
            return ok;
        }
        catch (Exception ex)
        {
            AppLog.Error("切换默认音频设备失败", ex);
            return false;
        }
    }

    public bool RestoreDefaults(string? consoleId, string? multimediaId)
    {
        bool ok = true;
        try
        {
            var policy = CreatePolicy();
            if (!string.IsNullOrEmpty(consoleId))
            {
                int hr = policy.SetDefaultEndpoint(consoleId, (int)Role.Console);
                if (hr != 0) ok = false;
            }
            if (!string.IsNullOrEmpty(multimediaId))
            {
                int hr = policy.SetDefaultEndpoint(multimediaId, (int)Role.Multimedia);
                if (hr != 0) ok = false;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复默认音频设备失败", ex);
            ok = false;
        }
        return ok;
    }

    public bool TryGetMute(string deviceId, out bool mute)
    {
        mute = false;
        if (string.IsNullOrEmpty(deviceId)) return false;
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(deviceId);
            if (dev == null) return false;
            mute = dev.AudioEndpointVolume.Mute;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取静音状态失败 ({deviceId}): {ex.Message}");
            return false;
        }
    }

    public bool SetMute(string deviceId, bool mute)
    {
        if (string.IsNullOrEmpty(deviceId)) return false;
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(deviceId);
            if (dev == null) return false;
            dev.AudioEndpointVolume.Mute = mute;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"设置静音状态失败 ({deviceId}): {ex.Message}");
            return false;
        }
    }

    public AudioDeviceInfo? FindDevice(string deviceId)
    {
        var devices = GetActiveDevices(out _);
        return devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Picks the "silent capture" helper endpoint used only by the pc-only mode when
    /// Sunshine must be bound to a silent output before audio capture initialises.
    /// </summary>
    public AudioDeviceInfo? FindHelper(string pcDeviceId, string preferredHelperId)
    {
        var devices = GetActiveDevices(out _);
        if (!string.IsNullOrEmpty(preferredHelperId))
        {
            var preferred = devices.FirstOrDefault(d => string.Equals(d.Id, preferredHelperId, StringComparison.OrdinalIgnoreCase));
            if (preferred != null && !string.Equals(preferred.Id, pcDeviceId, StringComparison.OrdinalIgnoreCase))
                return preferred;
        }
        return devices.FirstOrDefault(d => !string.Equals(d.Id, pcDeviceId, StringComparison.OrdinalIgnoreCase));
    }
}
