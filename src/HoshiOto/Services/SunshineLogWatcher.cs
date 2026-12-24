using System.Text;
using Microsoft.Win32;

namespace HoshiOto.Services;

/// <summary>
/// Tails the Sunshine log file for stream lifecycle events. Polling (instead of
/// FileSystemWatcher) is used so log rotation / truncation can be handled reliably.
/// </summary>
public sealed class SunshineLogWatcher : IDisposable
{
    private readonly string _customPath;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly object _pollGate = new();
    private readonly StringBuilder _text = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private string? _path;
    private long _offset;
    private bool _announcedUnavailable;

    /// <summary>A complete new log line (without line terminator).</summary>
    public event Action<string>? Line;

    /// <summary>The log file was rotated or truncated.</summary>
    public event Action? Rotated;

    public event Action? StatusChanged;

    public string? ResolvedPath
    {
        get { lock (_pollGate) return _path; }
    }

    public bool IsAvailable
    {
        get { lock (_pollGate) return _path != null; }
    }

    public SunshineLogWatcher(string? customPath)
    {
        _customPath = customPath?.Trim() ?? "";
        _thread = new Thread(Loop) { IsBackground = true, Name = "SunshineLogWatcher" };
    }

    public void Start()
    {
        lock (_pollGate)
        {
            _path = ResolvePath();
            if (_path != null)
            {
                ScanExistingAndSeekEnd();
            }
            else
            {
            }
        }
        _thread.Start();
    }

    private string? ResolvePath()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_customPath))
            {
                return File.Exists(_customPath) ? _customPath : null;
            }

            var candidates = new List<string>();
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(pf))
                candidates.Add(Path.Combine(pf, "Sunshine", "config", "sunshine.log"));

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SunshineService");
                var imagePath = key?.GetValue("ImagePath") as string;
                if (!string.IsNullOrWhiteSpace(imagePath))
                {
                    var s = imagePath.Trim().Trim('"');
                    var dir = Path.GetDirectoryName(s);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        // sunshinesvc.exe lives in <install>\tools ; config lives in <install>\config
                        var install = Path.GetDirectoryName(dir);
                        if (!string.IsNullOrEmpty(install))
                            candidates.Add(Path.Combine(install, "config", "sunshine.log"));
                        candidates.Add(Path.Combine(dir, "config", "sunshine.log"));
                    }
                }
            }
            catch { /* registry may be unavailable */ }

            foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(c)) return c;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("解析 Sunshine 日志路径失败: " + ex.Message);
        }
        return null;
    }

    /// <summary>
    /// Reads the existing log to find whether a session is currently active, then
    /// positions the reader at EOF. If active, a synthetic "session started" line is
    /// emitted so the service can attach to the in-progress stream.
    /// </summary>
    private void ScanExistingAndSeekEnd()
    {
        bool active = false;
        long length = 0;
        try
        {
            using var fs = new FileStream(_path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            length = fs.Length;
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            while (!sr.EndOfStream)
            {
                var line = sr.ReadLine();
                if (line == null) break;
                if (line.Contains("New streaming session started")) active = true;
                else if (line.Contains("CLIENT DISCONNECTED")) active = false;
            }
            _offset = fs.Length;
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取现有 Sunshine 日志失败: " + ex.Message);
            try { _offset = new FileInfo(_path!).Length; } catch { _offset = 0; }
        }

        if (active)
        {
            AppLog.Info("启动时发现 Sunshine 日志显示串流仍在进行，尝试接入当前会话");
            SafeRaiseLine("New streaming session started [active sessions: 1]");
        }
        _ = length;
    }

    private void Loop()
    {
        while (!_stop.IsSet)
        {
            try
            {
                PollOnce();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Sunshine 日志监视异常: " + ex.Message);
            }
            _stop.Wait(75);
        }
    }

    private void PollOnce()
    {
        lock (_pollGate)
        {
            if (_path == null)
            {
                var p = ResolvePath();
                if (p == null) return;
                _path = p;
                _text.Clear();
                _decoder.Reset();
                _offset = 0;
                ScanExistingAndSeekEnd();
                StatusChanged?.Invoke();
                return;
            }

            if (!File.Exists(_path))
            {
                _path = null;
                _text.Clear();
                _decoder.Reset();
                _offset = 0;
                StatusChanged?.Invoke();
                return;
            }

            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = fs.Length;
            if (len < _offset)
            {
                _offset = 0;
                _text.Clear();
                _decoder.Reset();
                AppLog.Info("检测到 Sunshine 日志轮转");
                Rotated?.Invoke();
            }
            else if (len == _offset)
            {
                return;
            }

            fs.Seek(_offset, SeekOrigin.Begin);
            var buf = new byte[64 * 1024];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length)];
            int read;
            while ((read = fs.Read(buf, 0, buf.Length)) > 0)
            {
                _offset += read;
                int n = _decoder.GetChars(buf, 0, read, chars, 0);
                _text.Append(chars, 0, n);
            }

            string all = _text.ToString();
            int idx = all.LastIndexOf('\n');
            if (idx < 0) return;
            var complete = all.Substring(0, idx);
            _text.Clear();
            _text.Append(all, idx + 1, all.Length - idx - 1);

            foreach (var raw in complete.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                SafeRaiseLine(line);
            }
        }
    }

    private void SafeRaiseLine(string line)
    {
        try
        {
            Line?.Invoke(line);
        }
        catch (Exception ex)
        {
            AppLog.Error("处理 Sunshine 日志事件时出错", ex);
        }
    }

    public void Dispose()
    {
        _stop.Set();
        try { _thread.Join(500); } catch { }
        _stop.Dispose();
    }
}
