using System.Runtime.InteropServices;

namespace HoshiOto.Services;

/// <summary>Sends synthesized keyboard input (Unicode characters / virtual keys) via SendInput.</summary>
public static class InputSender
{
    /// <summary>Marker stored in dwExtraInfo so our low-level hooks can recognise our own injections.</summary>
    public static readonly IntPtr Magic = new(0x484F5349); // "HOSI"

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const ushort VK_BACK = 0x08;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_TAB = 0x09;
    private const ushort VK_ESCAPE = 0x1B;
    private const ushort VK_SPACE = 0x20;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_H = 0x48;

    private static int _injecting;

    public static bool IsInjecting => Volatile.Read(ref _injecting) != 0;

    private static INPUT KeyInput(ushort vk, ushort scan, uint flags)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new INPUTUNION
            {
                ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, time = 0, dwExtraInfo = Magic }
            }
        };
    }

    private static void Send(INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        Interlocked.Increment(ref _injecting);
        try
        {
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
                AppLog.Warn($"SendInput 只发送了 {sent}/{inputs.Length} 个事件 err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex)
        {
            AppLog.Error("SendInput 异常", ex);
        }
        finally
        {
            // Keep the flag for a short moment; the low-level hook may be dispatched asynchronously.
            Thread.Sleep(20);
            Interlocked.Decrement(ref _injecting);
        }
    }

    /// <summary>Type literal text using Unicode key events (works for letters, numbers, punctuation, Chinese, etc.).</summary>
    public static void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var list = new List<INPUT>();
        foreach (char ch in text)
        {
            uint flags = KEYEVENTF_UNICODE;
            list.Add(KeyInput(0, ch, flags));
            list.Add(KeyInput(0, ch, flags | KEYEVENTF_KEYUP));
        }
        Send(list.ToArray());
    }

    public static void SendVirtualKey(ushort vk)
    {
        Send(new[]
        {
            KeyInput(vk, 0, 0),
            KeyInput(vk, 0, KEYEVENTF_KEYUP),
        });
    }

    public static void SendBackspace() => SendVirtualKey(VK_BACK);
    public static void SendEnter() => SendVirtualKey(VK_RETURN);
    public static void SendTab() => SendVirtualKey(VK_TAB);
    public static void SendEscape() => SendVirtualKey(VK_ESCAPE);

    /// <summary>Toggle the Windows input language (Win+Space).</summary>
    public static void SendLanguageSwitch()
    {
        Send(new[]
        {
            KeyInput(VK_LWIN, 0, 0),
            KeyInput(VK_SPACE, 0, 0),
            KeyInput(VK_SPACE, 0, KEYEVENTF_KEYUP),
            KeyInput(VK_LWIN, 0, KEYEVENTF_KEYUP),
        });
    }

    /// <summary>Open Windows voice typing (Win+H).</summary>
    public static void SendVoiceTyping()
    {
        Send(new[]
        {
            KeyInput(VK_LWIN, 0, 0),
            KeyInput(VK_H, 0, 0),
            KeyInput(VK_H, 0, KEYEVENTF_KEYUP),
            KeyInput(VK_LWIN, 0, KEYEVENTF_KEYUP),
        });
    }

    /// <summary>
    /// Send a lowercase ASCII letter / digit as a virtual-key stroke so the active system IME
    /// (e.g. Microsoft Pinyin) can compose Chinese candidates. Not for uppercase or punctuation.
    /// </summary>
    public static bool SendAsciiVirtual(char ch)
    {
        ushort vk;
        if (ch >= 'a' && ch <= 'z') vk = (ushort)('A' + (ch - 'a'));
        else if (ch >= 'A' && ch <= 'Z') vk = (ushort)ch;
        else if (ch >= '0' && ch <= '9') vk = (ushort)('0' + (ch - '0'));
        else return false;
        SendVirtualKey(vk);
        return true;
    }

    /// <summary>Handle a token sent by the on-screen keyboard page.</summary>
    public static void SendToken(string token)
    {
        switch (token)
        {
            case "__backspace__": SendBackspace(); break;
            case "__enter__": SendEnter(); break;
            case "__tab__": SendTab(); break;
            case "__esc__": SendEscape(); break;
            case "__lang__": SendLanguageSwitch(); break;
            case "__voice__": SendVoiceTyping(); break;
            default:
                if (token.Length > 0) SendText(token);
                break;
        }
    }
}
