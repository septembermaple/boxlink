using System.Diagnostics;
using System.IO;

namespace BoxLink.Services;

/// <summary>外部工具启动器：PuTTY / WinSCP 探测与启动，HTTP 类交默认浏览器。</summary>
public class ExternalLauncher
{
    private readonly LogService _log;
    private readonly Func<string> _puttyPath;
    private readonly Func<string> _winScpPath;
    private readonly Func<string> _privateBrowserPath;

    public ExternalLauncher(LogService log, Func<string> puttyPath, Func<string> winScpPath,
        Func<string>? privateBrowserPath = null)
    {
        _log = log;
        _puttyPath = puttyPath;
        _winScpPath = winScpPath;
        _privateBrowserPath = privateBrowserPath ?? (() => "");
    }

    /// <summary>打开 SSH/TELNET/SFTP 会话。</summary>
    public bool OpenTerminal(string serviceType, string host, int port)
    {
        var type = serviceType.Trim().ToUpperInvariant();
        try
        {
            if (type == "SFTP")
            {
                var winscp = ResolveTool(_winScpPath(), "WinSCP.exe",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinSCP"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinSCP"));
                if (winscp is not null)
                {
                    Start(winscp, $"scp://{host}:{port}/");
                    return true;
                }
                // 回退用 PuTTY 的 SFTP 附带工具 psftp 不稳定，直接提示
                _log.Warn("未找到 WinSCP，SFTP 回退为 PuTTY SSH 会话");
                type = "SSH";
            }

            var putty = ResolveTool(_puttyPath(), "putty.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PuTTY"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "PuTTY"));
            if (putty is null)
            {
                _log.Error("未找到 PuTTY，请安装 PuTTY 或在设置中指定路径");
                return false;
            }

            var args = type switch
            {
                "TELNET" => $"-telnet {host} {port}",
                _ => $"-ssh {host} -P {port}",
            };
            Start(putty, args);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"打开终端失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>用默认浏览器打开 URL（HTTP/HTTPS/RTSP 等）。</summary>
    public void OpenUrl(string url)
    {
        try
        {
            Start(url, "");
        }
        catch (Exception ex)
        {
            _log.Error($"打开浏览器失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 用无痕/隐私模式打开 URL。优先使用全局设置指定的浏览器；
    /// 未指定时自动探测（Edge → Chrome → Firefox）；都没有则回退默认浏览器（非无痕）。
    /// </summary>
    public bool OpenUrlPrivate(string url)
    {
        try
        {
            var configured = _privateBrowserPath();
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (!File.Exists(configured))
                {
                    _log.Warn($"配置的无痕浏览器不存在（{configured}），回退自动探测");
                }
                else
                {
                    Start(configured, $"{PrivateArgs(configured)} {url}");
                    return true;
                }
            }
            var browsers = DetectBrowsers();
            if (browsers.Count > 0)
            {
                var (exe, _) = browsers[0];
                Start(exe, $"{PrivateArgs(exe)} {url}");
                return true;
            }
            _log.Warn("未找到 Edge/Chrome/Firefox，回退默认浏览器（非无痕）");
            OpenUrl(url);
            return false;
        }
        catch (Exception ex)
        {
            _log.Error($"无痕浏览器打开失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>按浏览器 exe 推断无痕/隐私模式参数。</summary>
    private static string PrivateArgs(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
        if (name == "msedge") return "--inprivate";
        if (name == "firefox") return "-private-window";
        return "--incognito"; // chrome 及其 chromium 内核分支
    }

    /// <summary>探测本机可用的带无痕/隐私模式的浏览器（Edge → Chrome → Firefox，各取第一个命中的）。</summary>
    public static List<(string Exe, string Name)> DetectBrowsers()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new (string Exe, string Name)[]
        {
            (Path.Combine(pfx86, "Microsoft", "Edge", "Application", "msedge.exe"), "Microsoft Edge"),
            (Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"), "Microsoft Edge"),
            (Path.Combine(pfx86, "Google", "Chrome", "Application", "chrome.exe"), "Google Chrome"),
            (Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"), "Google Chrome"),
            (Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe"), "Google Chrome"),
            (Path.Combine(pf, "Mozilla Firefox", "firefox.exe"), "Mozilla Firefox"),
            (Path.Combine(pfx86, "Mozilla Firefox", "firefox.exe"), "Mozilla Firefox"),
        };
        return candidates.Where(c => File.Exists(c.Exe))
            .GroupBy(c => c.Name)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>探测 Windows 自带 OpenSSH 的 ssh.exe（System32\OpenSSH 或 PATH）。无则返回 null。</summary>
    public static string? FindWindowsSsh()
    {
        var sys = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
        if (File.Exists(sys)) return sys;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var d in pathEnv.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            try
            {
                var p = Path.Combine(d.Trim(), "ssh.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    /// <summary>打开免密 SSH 终端（ssh.exe + 注入密钥，CMD 窗口直接进入设备 shell）。</summary>
    public bool OpenSshTerminalExe(string user, int port, string keyPath)
    {
        try
        {
            var ssh = FindWindowsSsh()!;
            // ServerAliveInterval=10：终端是独立隧道会话，同样受"云端无流量 15s 关会话"约束——
            // 30s 间隔会在用户不输入时被杀（终端打开后约 15s 即断）。10s 保活 + 120 次容忍：
            // 用户离开多久终端都保持存活，瞬时抖动也不会断。
            Start("cmd.exe", $"/k title {user}@device  (隧道 127.0.0.1:{port}) && " +
                             $"\"{ssh}\" -i \"{keyPath}\" -o BatchMode=yes -o StrictHostKeyChecking=no " +
                             $"-o UserKnownHostsFile=NUL -o ServerAliveInterval=10 -o ServerAliveCountMax=120 -p {port} {user}@127.0.0.1");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"打开 SSH 终端失败: {ex.Message}");
            return false;
        }
    }

    private void Start(string fileName, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = true,
        };
        _log.Info($"启动外部程序: {fileName} {arguments}");
        Process.Start(psi);
    }

    private static string? ResolveTool(string configured, string fileName, params string[] dirs)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (var d in dirs)
        {
            var p = Path.Combine(d, fileName);
            if (File.Exists(p)) return p;
        }
        // PATH 探测
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var d in pathEnv.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            var p = Path.Combine(d.Trim(), fileName);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
