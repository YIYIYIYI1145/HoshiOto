using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HoshiOto.Services;

public sealed class SunshineStateDto
{
    public bool Installed { get; set; }
    public string InstalledVersion { get; set; } = "";
    public bool ServiceRunning { get; set; }
    public string ServiceStatus { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string LatestMsiName { get; set; } = "";
    public long LatestMsiSize { get; set; }
    public bool LatestKnown { get; set; }
    public bool WingetAvailable { get; set; }
    public string WingetVersion { get; set; } = "";
    public bool Busy { get; set; }
    public string DeployMessage { get; set; } = "";
    public int DownloadPercent { get; set; }
    public bool ConfigConnected { get; set; }
    public bool ConfigBusy { get; set; }
    public string ConfigMessage { get; set; } = "";
    public Dictionary<string, string> ConfigValues { get; set; } = new();
    public Dictionary<string, string[]> FieldOptions { get; set; } = new();
    public bool RememberCredentials { get; set; }
    public string SavedUsername { get; set; } = "";
    public string SavedPassword { get; set; } = "";
    public List<SunshinePairingDto> Pairings { get; set; } = new();
    public bool PairingBusy { get; set; }
    public string PairingMessage { get; set; } = "";
    public string GeneratedUsername { get; set; } = "";
    public string GeneratedPassword { get; set; } = "";
    public int DuplicatePairingRecordCount { get; set; }
    public int DuplicatePairingGroupCount { get; set; }
}

public sealed class SunshinePairingDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
}

/// <summary>
/// Sunshine deployment helpers (official MSI via GitHub Releases, winget) and the
/// official local Web API config client. Credentials are only kept in memory for the
/// duration of a request and never returned in state snapshots.
/// </summary>
public sealed class SunshineService : IDisposable
{
    private const string LatestApi = "https://api.github.com/repos/SunshineStream/Sunshine/releases/latest";
    private const string LatestMsiFallback = "https://github.com/SunshineStream/Sunshine/releases/latest/download/Sunshine-Windows-AMD64-installer.msi";
    private const string WebRoot = "https://localhost:47990";
    private const string ConfigUrl = WebRoot + "/api/config";

    // Keys we are willing to read/write through the local API. Anything else from GET is ignored.
    private static readonly string[] EditableKeys =
    {
        "sunshine_name", "encoder", "capture", "output_name", "audio_sink", "port",
        "address_family", "origin_web_ui_allowed", "system_tray", "upnp"
    };

    private readonly object _gate = new();
    private readonly HttpClient _github;
    private readonly HttpClient _configHttp;

    private bool _installed;
    private string _installedVersion = "";
    private bool _serviceRunning;
    private string _serviceStatus = "";
    private string _installLocation = "";
    private string _latestVersion = "";
    private string _latestMsiName = "Sunshine-Windows-AMD64-installer.msi";
    private string _latestMsiUrl = "";
    private long _latestMsiSize;
    private bool _latestKnown;
    private bool _wingetAvailable;
    private string _wingetVersion = "";
    private bool _wingetChecked;
    private bool _busy;
    private string _deployMessage = "";
    private int _downloadPercent;
    private bool _configConnected;
    private bool _configBusy;
    private string _configMessage = "";
    private readonly Dictionary<string, string> _configValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _fieldOptions = new(StringComparer.OrdinalIgnoreCase);
    private string _sessionUser = "";
    private string _sessionPass = "";
    private bool _rememberCredentials;
    private string _savedUser = "";
    private string _savedPass = "";
    private string _generatedUser = "";
    private string _generatedPass = "";
    private List<SunshinePairingDto> _pairings = new();
    private bool _pairingBusy;
    private string _pairingMessage = "";
    private int _duplicatePairingRecordCount;
    private int _duplicatePairingGroupCount;
    private bool _disposed;

    public SunshineService()
    {
        _github = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _github.DefaultRequestHeaders.UserAgent.ParseAdd("HoshiOto/0.1.0");
        _github.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        var handler = new HttpClientHandler
        {
            // Sunshine's local Web UI uses a self-signed certificate on localhost.
            ServerCertificateCustomValidationCallback = (sender, cert, chain, errors) => true,
            // Bypass any system HTTP proxy for the local Sunshine API (127.0.0.1/localhost).
            UseProxy = false,
        };
        _configHttp = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        LoadSavedCredentials();
    }

    public SunshineStateDto GetState()
    {
        lock (_gate)
        {
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in EditableKeys)
                if (_configValues.TryGetValue(k, out var v)) copy[k] = v;
            return new SunshineStateDto
            {
                Installed = _installed,
                InstalledVersion = _installedVersion,
                ServiceRunning = _serviceRunning,
                ServiceStatus = _serviceStatus,
                InstallLocation = _installLocation,
                LatestVersion = _latestVersion,
                LatestMsiName = _latestMsiName,
                LatestMsiSize = _latestMsiSize,
                LatestKnown = _latestKnown,
                WingetAvailable = _wingetAvailable,
                WingetVersion = _wingetVersion,
                Busy = _busy,
                DeployMessage = _deployMessage,
                DownloadPercent = _downloadPercent,
                ConfigConnected = _configConnected,
                ConfigBusy = _configBusy,
                ConfigMessage = _configMessage,
                ConfigValues = copy,
                FieldOptions = _fieldOptions.ToDictionary(k => k.Key, v => (string[])v.Value.Clone()),
                RememberCredentials = _rememberCredentials,
                SavedUsername = _rememberCredentials ? _savedUser : "",
                SavedPassword = _rememberCredentials ? _savedPass : "",
                Pairings = _pairings.Select(p => new SunshinePairingDto { Id = p.Id, Name = p.Name, Address = p.Address }).ToList(),
                PairingBusy = _pairingBusy,
                PairingMessage = _pairingMessage,
                GeneratedUsername = _generatedUser,
                GeneratedPassword = _generatedPass,
                DuplicatePairingRecordCount = _duplicatePairingRecordCount,
                DuplicatePairingGroupCount = _duplicatePairingGroupCount,
            };
        }
    }

    // ------------------------------------------------------------------
    //  Optional remembered credentials (Windows DPAPI, current user only)
    // ------------------------------------------------------------------
    private static string CredentialFile => Path.Combine(AppPaths.RoamingDir, "sunshine-credentials.dat");

    private void LoadSavedCredentials()
    {
        try
        {
            if (!File.Exists(CredentialFile)) return;
            byte[] encrypted = File.ReadAllBytes(CredentialFile);
            byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            using var doc = JsonDocument.Parse(plain);
            string u = doc.RootElement.TryGetProperty("username", out var ue) ? (ue.GetString() ?? "") : "";
            string p = doc.RootElement.TryGetProperty("password", out var pe) ? (pe.GetString() ?? "") : "";
            if (u.Length == 0 || p.Length == 0) return;
            _savedUser = u;
            _savedPass = p;
            _sessionUser = u;
            _sessionPass = p;
            _rememberCredentials = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取已记住的 Sunshine 账号失败: " + ex.Message);
        }
    }

    private void PersistCredentials(string username, string password)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RoamingDir);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new { username, password });
            byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(CredentialFile, encrypted);
            _savedUser = username;
            _savedPass = password;
        }
        catch (Exception ex)
        {
            AppLog.Warn("保存 Sunshine 账号失败: " + ex.Message);
        }
    }

    public bool HasSavedCredentials
    {
        get { lock (_gate) return _rememberCredentials && _savedUser.Length > 0 && _savedPass.Length > 0; }
    }

    public async Task<bool> AutoLoginAsync(Action changed)
    {
        string u, p;
        lock (_gate) { u = _savedUser; p = _savedPass; }
        if (u.Length == 0 || p.Length == 0) return false;
        // At Windows logon both apps may start together; retry while the local Sunshine Web UI is still starting.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            await ConfigLoginAsync(u, p, changed).ConfigureAwait(false);
            bool connected;
            string msg;
            lock (_gate) { connected = _configConnected; msg = _configMessage; }
            if (connected) return true;
            if (!msg.Contains("无法连接", StringComparison.Ordinal)) return false; // wrong password etc.: do not hammer retries
            await Task.Delay(2000).ConfigureAwait(false);
        }
        return false;
    }

    public void SetRememberCredentials(bool on)
    {
        lock (_gate)
        {
            _rememberCredentials = on;
            if (!on)
            {
                _savedUser = "";
                _savedPass = "";
                try { if (File.Exists(CredentialFile)) File.Delete(CredentialFile); } catch { }
            }
            else if (_sessionUser.Length > 0 && _sessionPass.Length > 0)
            {
                PersistCredentials(_sessionUser, _sessionPass);
            }
        }
    }

    // ------------------------------------------------------------------
    //  Duplicate certificate detection (Sunshine 2026.914 pairing bug)
    // ------------------------------------------------------------------
    private List<List<string>> ReadDuplicatePairingUuidGroups()
    {
        var result = new List<List<string>>();
        try
        {
            string stateFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Sunshine", "config", "sunshine_state.json");
            if (!File.Exists(stateFile)) return result;
            using var doc = JsonDocument.Parse(File.ReadAllText(stateFile));
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("root", out var nestedRoot) && nestedRoot.ValueKind == JsonValueKind.Object)
                root = nestedRoot;
            if (!root.TryGetProperty("named_devices", out var devs) || devs.ValueKind != JsonValueKind.Array) return result;

            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var d in devs.EnumerateArray())
            {
                string cert = d.TryGetProperty("cert", out var ce) ? (ce.GetString() ?? "") : "";
                string uuid = d.TryGetProperty("uuid", out var ue) ? (ue.GetString() ?? "") : "";
                cert = cert.Trim();
                uuid = uuid.Trim();
                if (cert.Length == 0 || uuid.Length == 0) continue;
                if (!groups.TryGetValue(cert, out var list)) groups[cert] = list = new List<string>();
                list.Add(uuid);
            }
            foreach (var g in groups.Values)
                if (g.Count > 1) result.Add(g);
        }
        catch { }
        return result;
    }

    private void RefreshDuplicatePairingInfo()
    {
        var groups = ReadDuplicatePairingUuidGroups();
        int records = groups.Sum(g => g.Count);
        lock (_gate)
        {
            _duplicatePairingRecordCount = records;
            _duplicatePairingGroupCount = groups.Count;
        }
    }

    // ------------------------------------------------------------------
    //  Local detection
    // ------------------------------------------------------------------
    public void RefreshLocal()
    {
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sunshine", "sunshine.exe");
            bool installed = File.Exists(exe);
            string version = "";
            string location = "";
            if (installed)
            {
                try { version = FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? ""; } catch { }
                location = Path.GetDirectoryName(exe) ?? "";
            }

            bool running = false;
            string status = installed ? "未检测到服务" : "未安装";
            try
            {
                var r = RunCapture("sc.exe", "query SunshineService", 2500);
                if (r.Exit == 0)
                {
                    var m = Regex.Match(r.Out, @"STATE\s*:\s*\d+\s+(\w+)", RegexOptions.IgnoreCase);
                    if (m.Success) status = m.Groups[1].Value.ToUpperInvariant();
                    running = string.Equals(status, "RUNNING", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }

            lock (_gate)
            {
                _installed = installed;
                _installedVersion = version;
                _installLocation = location;
                _serviceRunning = running;
                _serviceStatus = status;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("检测 Sunshine 失败: " + ex.Message);
        }

        if (!_wingetChecked)
        {
            try
            {
                string winget = WingetPath();
                if (File.Exists(winget))
                {
                    var v = RunCapture(winget, "--version", 4000);
                    lock (_gate)
                    {
                        _wingetAvailable = v.Exit == 0 && !string.IsNullOrWhiteSpace(v.Out);
                        _wingetVersion = v.Out.Trim();
                        _wingetChecked = true;
                    }
                }
            }
            catch { }
        }
        RefreshDuplicatePairingInfo();
    }

    private static string WingetPath()
    {
        string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(p) ? p : "winget.exe";
    }

    private static (int Exit, string Out, string Err) RunCapture(string file, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file, Arguments = args, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "cannot start");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return (-2, "", "timeout");
            }
            Task.WaitAll(new Task[] { outTask, errTask }, 1000);
            return (p.ExitCode, outTask.IsCompleted ? outTask.Result : "", errTask.IsCompleted ? errTask.Result : "");
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    // ------------------------------------------------------------------
    //  Latest release from GitHub
    // ------------------------------------------------------------------
    public async Task RefreshLatestAsync()
    {
        try
        {
            string json = await _github.GetStringAsync(LatestApi).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            string url = "";
            string name = "Sunshine-Windows-AMD64-installer.msi";
            long size = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string n = a.TryGetProperty("name", out var ne) ? (ne.GetString() ?? "") : "";
                    if (!n.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    url = a.TryGetProperty("browser_download_url", out var ue) ? (ue.GetString() ?? "") : "";
                    if (a.TryGetProperty("size", out var se)) size = se.GetInt64();
                    break;
                }
            }
            if (string.IsNullOrEmpty(url))
                throw new Exception("GitHub Release 里没有找到 Sunshine-Windows-AMD64-installer.msi");
            lock (_gate)
            {
                _latestVersion = tag.TrimStart('v');
                _latestMsiName = name;
                _latestMsiUrl = url;
                _latestMsiSize = size;
                _latestKnown = true;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                // Even when the API is rate-limited or offline, this stable redirect URL still points at the latest asset.
                _latestMsiUrl = LatestMsiFallback;
                _latestMsiName = "Sunshine-Windows-AMD64-installer.msi";
                _latestKnown = false;
                if (string.IsNullOrEmpty(_deployMessage))
                    _deployMessage = "检查最新版失败：" + ex.Message + "（仍可尝试通过官方 latest 链接下载）";
            }
        }
    }

    // ------------------------------------------------------------------
    //  Deployment: A) official MSI (silent), B) winget — then auto-create account if none
    // ------------------------------------------------------------------
    private static string GeneratePassword8()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        while (true)
        {
            char[] c = new char[8];
            for (int i = 0; i < c.Length; i++) c[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            if (c.Any(char.IsUpper) && c.Any(char.IsLower) && c.Any(char.IsDigit)) return new string(c);
        }
    }

    private async Task<bool> WaitForServiceRunningAsync(int timeoutSeconds, Action changed)
    {
        for (int i = 0; i < timeoutSeconds; i++)
        {
            RefreshLocal();
            bool running;
            lock (_gate) running = _serviceRunning;
            if (running) return true;
            if (i % 3 == 0) changed();
            await Task.Delay(1000).ConfigureAwait(false);
        }
        return false;
    }

    private async Task<string> EnsureAccountAfterInstallAsync(Action changed)
    {
        string user = "hoshi";
        string pass = GeneratePassword8();
        try
        {
            // Fresh installs may take a few seconds before the Web UI port is accepting connections.
            HttpResponseMessage? okResp = null;
            string lastError = "";
            int lastStatus = 0;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, WebRoot + "/api/password");
                    req.Content = new StringContent(JsonSerializer.Serialize(new { currentUsername = "", currentPassword = "", newUsername = user, newPassword = pass, confirmNewPassword = pass }), Encoding.UTF8, "application/json");
                    using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
                    lastStatus = (int)resp.StatusCode;
                    if (resp.IsSuccessStatusCode)
                    {
                        okResp = resp;
                        break;
                    }
                    if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                        return "Sunshine 已有账号，未覆盖；请输入现有账号密码后连接。";
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
                await Task.Delay(1000).ConfigureAwait(false);
            }
            if (okResp == null)
                return lastStatus != 0
                    ? $"已安装，但自动创建账号返回 HTTP {lastStatus}。"
                    : "已安装，但暂时连不上 Sunshine Web API：" + lastError;

            using (okResp)
            {
                lock (_gate)
                {
                    _generatedUser = user;
                    _generatedPass = pass;
                    _sessionUser = user;
                    _sessionPass = pass;
                    if (_rememberCredentials) PersistCredentials(user, pass);
                }
            }
            await ConfigLoginAsync(user, pass, changed).ConfigureAwait(false);
            return $"已安装并创建账号 {user}，密码见下方，请保存。";
        }
        catch (Exception ex)
        {
            return "已安装，但自动创建账号失败：" + ex.Message;
        }
    }

    public async Task DeployMsiAsync(Action changed)
    {
        lock (_gate)
        {
            if (_busy) return;
            _busy = true;
            _downloadPercent = 0;
            _deployMessage = "正在查询 GitHub 最新 Release…";
        }
        changed();
        try
        {
            await RefreshLatestAsync().ConfigureAwait(false);
            string url, name;
            lock (_gate) { url = _latestMsiUrl; name = _latestMsiName; }
            string dir = Path.Combine(AppPaths.LocalDir, "sunshine");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, name);
            lock (_gate) _deployMessage = "正在下载官方 MSI…";
            changed();

            using (var resp = await _github.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0;
                string temp = target + ".download";
                await using (var fs = File.Create(temp))
                await using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    byte[] buf = new byte[81920];
                    long done = 0;
                    DateTime last = DateTime.MinValue;
                    int read;
                    while ((read = await stream.ReadAsync(buf).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buf.AsMemory(0, read)).ConfigureAwait(false);
                        done += read;
                        int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                        if ((DateTime.UtcNow - last).TotalMilliseconds >= 150)
                        {
                            last = DateTime.UtcNow;
                            lock (_gate) { _downloadPercent = pct; _deployMessage = $"正在下载官方 MSI… {pct}%"; }
                            changed();
                        }
                    }
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
            }

            long size = new FileInfo(target).Length;
            lock (_gate)
            {
                _downloadPercent = 100;
                _deployMessage = $"下载完成（{size / 1024 / 1024} MB），正在静默安装…（如弹 UAC 请允许）";
            }
            changed();

            var psi = new ProcessStartInfo
            {
                FileName = "msiexec.exe",
                Arguments = $"/i \"{target}\" /qn /norestart",
                UseShellExecute = true,
                Verb = "runas",
            };
            using var proc = Process.Start(psi) ?? throw new Exception("无法启动 msiexec");
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(4)).ConfigureAwait(false);
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            lock (_gate) _deployMessage = "安装程序已结束，正在等待 Sunshine 服务…";
            changed();
            bool running = await WaitForServiceRunningAsync(45, changed).ConfigureAwait(false);
            if (!running)
            {
                lock (_gate) _deployMessage = $"MSI 已结束（退出码 {code}），但 Sunshine 服务未运行。请查看安装日志或手动安装。";
                return;
            }
            lock (_gate) _deployMessage = "Sunshine 服务已运行，正在检查账号…";
            changed();
            string accountMsg = await EnsureAccountAfterInstallAsync(changed).ConfigureAwait(false);
            lock (_gate) _deployMessage = accountMsg;
        }
        catch (TimeoutException)
        {
            lock (_gate) _deployMessage = "MSI 安装等待超时，请稍后点「重新检测」查看结果。";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            lock (_gate) _deployMessage = "已取消管理员授权，Sunshine 未安装。";
        }
        catch (Exception ex)
        {
            lock (_gate) _deployMessage = "MSI 部署失败：" + ex.Message;
            AppLog.Warn("Sunshine MSI 部署失败: " + ex.Message);
        }
        finally
        {
            lock (_gate) _busy = false;
            changed();
        }
    }

    public async Task DeployWingetAsync(Action changed)
    {
        lock (_gate)
        {
            if (_busy) return;
            _busy = true;
            _deployMessage = "正在通过 winget 安装 Sunshine…（如弹 UAC 请允许）";
        }
        changed();
        try
        {
            RefreshLocal();
            string winget = WingetPath();
            var psi = new ProcessStartInfo
            {
                FileName = winget,
                Arguments = "install --id LizardByte.Sunshine -e --silent --accept-package-agreements --accept-source-agreements",
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = Process.Start(psi) ?? throw new Exception("无法启动 winget");
            await p.WaitForExitAsync().ConfigureAwait(false);
            int code = -1;
            try { code = p.ExitCode; } catch { }
            lock (_gate) _deployMessage = $"winget 已结束（退出码 {code}），正在等待 Sunshine 服务…";
            changed();
            bool running = await WaitForServiceRunningAsync(45, changed).ConfigureAwait(false);
            if (!running)
            {
                lock (_gate) _deployMessage = $"winget 退出码 {code}，Sunshine 服务未运行；请查看 winget 窗口或重新检测。";
                return;
            }
            lock (_gate) _deployMessage = "Sunshine 服务已运行，正在检查账号…";
            changed();
            string accountMsg = await EnsureAccountAfterInstallAsync(changed).ConfigureAwait(false);
            lock (_gate) _deployMessage = accountMsg;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            lock (_gate) _deployMessage = "已取消管理员授权，winget 未安装。";
        }
        catch (Exception ex)
        {
            lock (_gate) _deployMessage = "winget 部署失败：" + ex.Message;
            AppLog.Warn("Sunshine winget 部署失败: " + ex.Message);
        }
        finally
        {
            lock (_gate) _busy = false;
            changed();
        }
    }

    public async Task<(bool Ok, string Message)> CloseRunningApplicationAsync()
    {
        string user, pass;
        lock (_gate)
        {
            if (_sessionUser.Length == 0 || _sessionPass.Length == 0)
                return (false, "请先在 Sunshine 页连接账号，再结束串流。");
            user = _sessionUser;
            pass = _sessionPass;
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, WebRoot + "/api/apps/close");
            req.Headers.Authorization = BasicAuth(user, pass);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _configHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return (true, "已结束串流。");
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return (false, "Sunshine 登录已失效，请重新连接账号。");
            return (false, $"结束串流失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
        }
        catch (Exception ex)
        {
            return (false, "结束串流失败：" + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> RestartProcessAsync()
    {
        string user, pass;
        lock (_gate) { user = _sessionUser; pass = _sessionPass; }
        if (user.Length == 0 || pass.Length == 0) return (false, "请先在 Sunshine 页连接账号。");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Post, WebRoot + "/api/restart");
            req.Headers.Authorization = BasicAuth(user, pass);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _configHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode
                ? (true, "已重启 Sunshine 并结束当前串流。")
                : (false, $"重启 Sunshine 失败：HTTP {(int)resp.StatusCode}");
        }
        catch (OperationCanceledException) { return (true, "已重启 Sunshine 并结束当前串流。"); }
        catch (HttpRequestException) { return (true, "已重启 Sunshine 并结束当前串流。"); }
        catch (Exception ex) { return (false, "重启 Sunshine 失败：" + ex.Message); }
    }

    public async Task<(bool Ok, string Message)> ControlServiceAsync(string action, Action changed)
    {
        string verb = action == "stop" ? "关闭" : action == "start" ? "启动" : "重启";
        lock (_gate)
        {
            if (_busy) return (false, "Sunshine 正在执行其他操作，请稍候。");
            _busy = true;
            _downloadPercent = 0;
            _deployMessage = $"正在{verb} Sunshine 服务…（需要管理员确认）";
        }
        changed();
        try
        {
            string script = action switch
            {
                "stop" => "Stop-Service -Name 'SunshineService' -Force -ErrorAction Stop",
                "start" => "Start-Service -Name 'SunshineService' -ErrorAction Stop",
                "restart" => "Restart-Service -Name 'SunshineService' -Force -ErrorAction Stop",
                _ => throw new ArgumentException("未知的 Sunshine 服务操作"),
            };
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi) ?? throw new Exception("无法启动管理员操作");
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            if (code != 0)
            {
                string err = $"{verb} Sunshine 失败（退出码 {code}）。";
                lock (_gate) _deployMessage = err;
                return (false, err);
            }
            RefreshLocal();
            if (action == "stop")
            {
                for (int i = 0; i < 20; i++)
                {
                    RefreshLocal();
                    bool running;
                    lock (_gate) running = _serviceRunning;
                    if (!running) break;
                    await Task.Delay(500).ConfigureAwait(false);
                }
                bool stillRunning;
                lock (_gate) stillRunning = _serviceRunning;
                string msg = stillRunning ? "已发送关闭请求，但 Sunshine 服务仍在运行；请稍后再试。" : "Sunshine 已关闭。点击右上角 Sunshine 按钮可重新启动。";
                lock (_gate) _deployMessage = msg;
                return (!stillRunning, msg);
            }
            bool ok = await WaitForServiceRunningAsync(30, changed).ConfigureAwait(false);
            string done = ok ? $"Sunshine 已{verb}。" : $"{verb} Sunshine 失败：服务未运行。";
            lock (_gate) _deployMessage = done;
            return (ok, done);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            string msg = "已取消管理员授权，Sunshine 服务未更改。";
            lock (_gate) _deployMessage = msg;
            return (false, msg);
        }
        catch (TimeoutException)
        {
            string msg = $"{verb} Sunshine 超时，请稍后重新检测。";
            lock (_gate) _deployMessage = msg;
            return (false, msg);
        }
        catch (Exception ex)
        {
            string msg = $"{verb} Sunshine 失败：" + ex.Message;
            lock (_gate) _deployMessage = msg;
            return (false, msg);
        }
        finally
        {
            lock (_gate) _busy = false;
            RefreshLocal();
            changed();
        }
    }

    // ------------------------------------------------------------------
    //  S3: official local Web API config (HTTP Basic, self-signed localhost)
    // ------------------------------------------------------------------
    private static AuthenticationHeaderValue BasicAuth(string username, string password)
    {
        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));
        return new AuthenticationHeaderValue("Basic", token);
    }

    public async Task ConfigLoginAsync(string username, string password, Action changed)
    {
        lock (_gate)
        {
            if (_configBusy) return;
            _configBusy = true;
            _configMessage = "正在连接 Sunshine Web API…";
            _configConnected = false;
        }
        changed();
        try
        {
            var result = await FetchConfigAsync(username, password).ConfigureAwait(false);
            bool ok = result.Ok;
            lock (_gate)
            {
                _configValues.Clear();
                if (ok)
                {
                    foreach (var k in EditableKeys)
                        if (result.Values.TryGetValue(k, out var v)) _configValues[k] = v;
                    _configConnected = true;
                    _sessionUser = username;
                    _sessionPass = password;
                    if (_rememberCredentials) PersistCredentials(username, password);
                    _configMessage = $"已连接 Sunshine · 读取到 {_configValues.Count} 项可编辑配置";
                }
                else
                {
                    _configConnected = false;
                    _configMessage = result.Message;
                    _fieldOptions.Clear();
                    _pairings = new();
                }
            }
            if (ok)
            {
                await LoadFieldOptionsAsync(username, password).ConfigureAwait(false);
                await RefreshPairingsAsync(changed).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            lock (_gate) { _configConnected = false; _configMessage = "连接失败：" + ex.Message; }
        }
        finally
        {
            lock (_gate) _configBusy = false;
            changed();
        }
    }

    private async Task LoadFieldOptionsAsync(string username, string password)
    {
        var opts = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, WebRoot + "/api/displays");
            req.Headers.Authorization = BasicAuth(username, password);
            using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("displays", out var displays))
                {
                    var list = new List<string>();
                    if (displays.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in displays.EnumerateObject())
                            if (!string.IsNullOrWhiteSpace(p.Name)) list.Add(p.Name);
                    }
                    else if (displays.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var it in displays.EnumerateArray())
                        {
                            if (it.ValueKind == JsonValueKind.String) list.Add(it.GetString() ?? "");
                            else if (it.ValueKind == JsonValueKind.Object)
                            {
                                string? v = (it.TryGetProperty("id", out var a) ? a.GetString() : null) ??
                                            (it.TryGetProperty("value", out var b) ? b.GetString() : null) ??
                                            (it.TryGetProperty("name", out var c) ? c.GetString() : null);
                                if (!string.IsNullOrWhiteSpace(v)) list.Add(v!);
                            }
                        }
                    }
                    list.RemoveAll(string.IsNullOrWhiteSpace);
                    if (list.Count > 0) opts["output_name"] = list.Distinct().ToArray();
                }
            }
        }
        catch { }

        lock (_gate)
        {
            _fieldOptions.Clear();
            foreach (var kv in opts) _fieldOptions[kv.Key] = kv.Value;
        }
    }

    private static List<SunshinePairingDto> ParsePairings(string body)
    {
        var result = new List<SunshinePairingDto>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("pairings", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in arr.EnumerateArray())
                {
                    var dto = new SunshinePairingDto
                    {
                        Id = p.TryGetProperty("id", out var id) ? (id.GetString() ?? "") : "",
                        Name = p.TryGetProperty("name", out var name) ? (name.GetString() ?? "") : "",
                        Address = p.TryGetProperty("address", out var addr) ? (addr.GetString() ?? "") : "",
                    };
                    if (dto.Id.Length > 0) result.Add(dto);
                }
            }
        }
        catch { }
        return result;
    }

    public async Task RefreshPairingsAsync(Action changed)
    {
        RefreshDuplicatePairingInfo();
        string user, pass;
        lock (_gate)
        {
            if (_pairingBusy || _sessionUser.Length == 0 || _sessionPass.Length == 0) return;
            _pairingBusy = true;
            user = _sessionUser;
            pass = _sessionPass;
        }
        changed();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, WebRoot + "/api/pin");
            req.Headers.Authorization = BasicAuth(user, pass);
            using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                lock (_gate)
                {
                    _pairings = new();
                    _pairingMessage = resp.StatusCode == System.Net.HttpStatusCode.Unauthorized
                        ? "Sunshine 登录已失效，请重新连接。"
                        : $"读取待配对请求失败：HTTP {(int)resp.StatusCode}";
                }
            }
            else
            {
                var list = ParsePairings(body);
                lock (_gate)
                {
                    _pairings = list;
                    _pairingMessage = list.Count == 0
                        ? "暂无待配对请求。请在 Moonlight 里发起配对后等待它出现。"
                        : $"发现 {list.Count} 个待配对请求。";
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _pairingMessage = "读取待配对请求失败：" + ex.Message;
        }
        finally
        {
            lock (_gate) _pairingBusy = false;
            changed();
        }
    }

    public async Task SubmitPinAsync(string pairingId, string pin, Action changed)
    {
        if (!Regex.IsMatch(pin ?? "", @"^\d{4}$"))
        {
            lock (_gate) _pairingMessage = "请输入 Moonlight 显示的 4 位数字 PIN。";
            changed();
            return;
        }
        string user, pass, clientName = "Moonlight";
        lock (_gate)
        {
            if (_pairingBusy) return;
            var pending = _pairings.FirstOrDefault(p => p.Id == pairingId);
            if (pending == null || _sessionUser.Length == 0 || _sessionPass.Length == 0)
            {
                _pairingMessage = "请先刷新待配对设备并选择一台。";
                changed();
                return;
            }
            _pairingBusy = true;
            user = _sessionUser;
            pass = _sessionPass;
            if (!string.IsNullOrWhiteSpace(pending.Name)) clientName = pending.Name;
            _pairingMessage = "正在配对…请在 Moonlight 上确认。";
        }
        changed();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, WebRoot + "/api/pin");
            req.Headers.Authorization = BasicAuth(user, pass);
            req.Content = new StringContent(JsonSerializer.Serialize(new { pairing_id = pairingId, pin, name = clientName }), Encoding.UTF8, "application/json");
            using var resp = await _configHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                bool ok = false;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.True) ok = true;
                }
                catch { }
                lock (_gate) _pairingMessage = ok ? "配对成功。" : "配对失败：PIN 错误，或请求已超时/被取消。";
            }
            else if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                lock (_gate) _pairingMessage = "Sunshine 登录已失效，请重新连接。";
            }
            else
            {
                lock (_gate) _pairingMessage = $"配对失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _pairingMessage = "配对失败：" + ex.Message;
        }
        finally
        {
            RefreshDuplicatePairingInfo();
            lock (_gate) _pairingBusy = false;
            changed();
        }
    }

    public async Task CancelPairingAsync(string pairingId, Action changed)
    {
        string user, pass;
        lock (_gate)
        {
            if (_pairingBusy || _sessionUser.Length == 0 || _sessionPass.Length == 0) return;
            _pairingBusy = true;
            user = _sessionUser;
            pass = _sessionPass;
        }
        changed();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, WebRoot + "/api/pin");
            req.Headers.Authorization = BasicAuth(user, pass);
            req.Content = new StringContent(JsonSerializer.Serialize(new { pairing_id = pairingId }), Encoding.UTF8, "application/json");
            using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
            lock (_gate)
            {
                _pairingMessage = resp.IsSuccessStatusCode
                    ? "已取消该配对请求。"
                    : $"取消配对失败：HTTP {(int)resp.StatusCode}";
                _pairings.RemoveAll(p => p.Id == pairingId);
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _pairingMessage = "取消配对失败：" + ex.Message;
        }
        finally
        {
            lock (_gate) _pairingBusy = false;
            changed();
        }
    }

    public async Task RepairDuplicatePairingsAsync(Action changed)
    {
        var groups = ReadDuplicatePairingUuidGroups();
        string user, pass;
        bool started = false;
        lock (_gate)
        {
            if (_pairingBusy) return;
            if (_sessionUser.Length == 0 || _sessionPass.Length == 0)
            {
                _pairingMessage = "请先连接 Sunshine。";
            }
            else if (groups.Count == 0)
            {
                _pairingMessage = "没有检测到重复配对记录。";
            }
            else
            {
                _pairingBusy = true;
                _pairingMessage = "正在重置重复配对记录…";
                started = true;
            }
            user = _sessionUser;
            pass = _sessionPass;
        }
        changed();
        if (!started) return;
        try
        {
            int removed = 0, failed = 0;
            foreach (var group in groups)
            {
                foreach (var uuid in group)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Post, WebRoot + "/api/clients/unpair");
                        req.Headers.Authorization = BasicAuth(user, pass);
                        req.Content = new StringContent(JsonSerializer.Serialize(new { uuid }), Encoding.UTF8, "application/json");
                        using var resp = await _configHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode) removed++;
                        else failed++;
                    }
                    catch { failed++; }
                }
            }
            lock (_gate)
            {
                _pairingMessage = removed > 0
                    ? $"已重置 {removed} 条重复配对记录（{groups.Count} 组证书）。请重新用 Moonlight 发起配对并输入 PIN。" +
                      (failed > 0 ? $" 另有 {failed} 条未成功，请稍后重试。" : "")
                    : "重置重复配对失败，请查看 Sunshine 日志或稍后重试。";
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _pairingMessage = "重置重复配对失败：" + ex.Message;
        }
        finally
        {
            RefreshDuplicatePairingInfo();
            lock (_gate) _pairingBusy = false;
            changed();
        }
    }

    public async Task ConfigSaveAsync(string username, string password, Dictionary<string, string> changes, Action changed)
    {
        lock (_gate)
        {
            if (_configBusy) return;
            _configBusy = true;
            _configMessage = "正在保存到 Sunshine…";
            if (username.Length == 0 && _sessionUser.Length > 0) username = _sessionUser;
            if (password.Length == 0 && _sessionPass.Length > 0) password = _sessionPass;
        }
        changed();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ConfigUrl);
            req.Headers.Authorization = BasicAuth(username, password);
            // The API accepts a flat JSON object. HttpOnly? No: docs say values are written as strings.
            string json = JsonSerializer.Serialize(changes);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string hint = resp.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? "用户名或密码错误（HTTP 401）"
                    : $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                string detail = string.IsNullOrWhiteSpace(body) ? "" : " · " + body.Substring(0, Math.Min(120, body.Length));
                lock (_gate) _configMessage = "保存失败：" + hint + detail;
                return;
            }

            lock (_gate)
            {
                _sessionUser = username;
                _sessionPass = password;
                if (_rememberCredentials) PersistCredentials(username, password);
            }
            // Re-read so the displayed values reflect what Sunshine actually stored.
            var result = await FetchConfigAsync(username, password).ConfigureAwait(false);
            lock (_gate)
            {
                if (result.Ok)
                {
                    _configValues.Clear();
                    foreach (var k in EditableKeys)
                        if (result.Values.TryGetValue(k, out var v)) _configValues[k] = v;
                    _configConnected = true;
                    _configMessage = "已保存并重新读取配置。部分设置可能需要重启 Sunshine 后生效。";
                }
                else
                {
                    _configMessage = "已提交，但重新读取失败：" + result.Message;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _configMessage = "保存失败：" + ex.Message;
        }
        finally
        {
            lock (_gate) _configBusy = false;
            changed();
        }
    }

    private async Task<(bool Ok, string Message, Dictionary<string, string> Values)> FetchConfigAsync(string username, string password)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ConfigUrl);
            req.Headers.Authorization = BasicAuth(username, password);
            using var resp = await _configHttp.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return (false, "用户名或密码错误（HTTP 401）。请填写 Sunshine Web UI 的管理员账号与密码。", new());
            if (!resp.IsSuccessStatusCode)
                return (false, $"Sunshine 返回 HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}", new());
            var dict = ParseConfig(body);
            if (dict == null) return (false, "Sunshine 返回的配置不是有效的 JSON 对象", new());
            return (true, "", dict);
        }
        catch (Exception ex)
        {
            return (false, "无法连接 Sunshine Web API：" + ex.Message, new());
        }
    }

    private static Dictionary<string, string>? ParseConfig(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("config", out var nested) && nested.ValueKind == JsonValueKind.Object) root = nested;
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in root.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String) dict[p.Name] = p.Value.GetString() ?? "";
                else if (p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    dict[p.Name] = p.Value.GetRawText();
            }
            return dict;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _github.Dispose(); } catch { }
        try { _configHttp.Dispose(); } catch { }
    }
}
