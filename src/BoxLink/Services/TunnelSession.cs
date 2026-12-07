using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>
/// 单条隧道会话：派生长命代理进程，跟踪 stdout 状态行，负责停止与清理。
/// 状态机 Starting → Active → Stopping → Stopped | Failed
/// </summary>
public class TunnelSession : IAsyncDisposable
{
    private static readonly Regex LocalServerRegex = new(@"^start local server\s*:(.+?)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly AgentProcessManager _agent;
    private readonly LogService _log;

    public TunnelSpec Spec { get; }
    public TunnelState State { get; private set; } = TunnelState.Starting;
    public int LocalPort { get; private set; }
    public string StatusMessage { get; private set; } = "启动中…";
    public DateTime StartedAt { get; } = DateTime.Now;

    /// <summary>展示用访问地址（按服务类型给出 scheme）。</summary>
    public string DisplayUrl =>
        LocalPort <= 0 ? "" :
        ServiceScheme switch
        {
            "http" => $"http://127.0.0.1:{LocalPort}",
            "https" => $"https://127.0.0.1:{LocalPort}",
            _ => $"tcp://127.0.0.1:{LocalPort}",
        };

    public string ServiceScheme =>
        Spec.ServiceType.Trim().ToLowerInvariant() switch
        {
            "http" => "http",
            "https" => "https",
            _ => "tcp",
        };

    public bool IsHttpFamily => ServiceScheme is "http" or "https";

    /// <summary>状态变更事件（代理进程线程触发，UI 需自行调度）。</summary>
    public event Action<TunnelSession>? StateChanged;
    /// <summary>代理输出行事件。</summary>
    public event Action<TunnelSession, string, bool>? OutputLine; // (session, line, isStderr)

    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _watchdog;
    private volatile bool _stopping;
    private volatile bool _tokenFetched;

    public TunnelSession(AgentProcessManager agent, LogService log, TunnelSpec spec)
    {
        _agent = agent;
        _log = log;
        Spec = spec;
    }

    /// <summary>启动代理进程（含本地端口探测分配）。</summary>
    public async Task StartAsync()
    {
        try
        {
            Spec.LocalPort = await AllocateFreePortAsync(Spec.LocalPort);
            var args = BuildArgs();
            _cts = new CancellationTokenSource();
            var psi = _agent.BuildStartInfo(args);

            _process = Process.Start(psi)
                ?? throw new InvalidOperationException("隧道代理进程启动失败");

            _log.Info($"隧道进程已启动 pid={_process.Id} localPort={Spec.LocalPort} " +
                      $"device={Spec.DeviceName} service={Spec.ServiceType} {Spec.ServiceIp}:{Spec.ServicePort}");

            _ = PumpOutputAsync(_process.StandardOutput, isStderr: false, _cts.Token);
            _ = PumpOutputAsync(_process.StandardError, isStderr: true, _cts.Token);
            _process.Exited += OnProcessExited;
            _process.EnableRaisingEvents = true;

            // 看门狗：20s 内没进入 Active 判死
            _watchdog = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(20_000, _cts!.Token);
                    if (State == TunnelState.Starting && !_stopping)
                    {
                        SetState(TunnelState.Failed, "启动超时（20s 内未完成本地监听）");
                        await KillAsync();
                    }
                }
                catch (TaskCanceledException) { }
            });
        }
        catch (Exception ex)
        {
            _log.Error($"隧道启动异常: {ex.Message}");
            SetState(TunnelState.Failed, ex.Message);
        }
    }

    private string BuildArgs()
    {
        var token = $"clientId{Guid.NewGuid():N}deviceName{Spec.DeviceName}productKey{Spec.ProductKey}timestamp{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        var signature = ComputeSignature(token, Spec.AccessSecret);
        var sb = new System.Text.StringBuilder();
        sb.Append($"-productKey {Q(Spec.ProductKey)} -deviceName {Q(Spec.DeviceName)}");
        sb.Append($" -accessKey {Q(Spec.AccessKey)} -accessSecret {Q(Spec.AccessSecret)}");
        sb.Append($" -serviceName {Q(Spec.ServiceName)} -serviceIP {Q(Spec.ServiceIp)} -servicePort {Spec.ServicePort}");
        sb.Append($" -serviceType {Q(Spec.ServiceType)} -localAddr 127.0.0.1:{Spec.LocalPort}");
        sb.Append($" -domain iot.aliyuncs.com -region {Q(Spec.Region)}");
        sb.Append($" -token {token} -signature {signature}");
        return sb.ToString();
    }

    /// <summary>签名算法推测为 HMAC-SHA1(token, accessSecret)，未决项见 AGENT_CONTRACT.md §7。</summary>
    private static string ComputeSignature(string token, string accessSecret)
    {
        try
        {
            using var hmac = new System.Security.Cryptography.HMACSHA1(System.Text.Encoding.UTF8.GetBytes(accessSecret ?? ""));
            return Convert.ToBase64String(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token)));
        }
        catch
        {
            return "";
        }
    }

    private static string Q(string s) => string.IsNullOrEmpty(s) ? "\"\"" : (s.Contains(' ') ? $"\"{s}\"" : s);

    private async Task PumpOutputAsync(StreamReader reader, bool isStderr, CancellationToken ct)
    {
        var buffer = new char[256];
        var sb = new System.Text.StringBuilder();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await reader.ReadAsync(buffer, ct);
                if (n == 0) break;
                sb.Append(buffer, 0, n);
                // 逐行分发
                while (true)
                {
                    var text = sb.ToString();
                    var idx = text.IndexOfAny(['\r', '\n']);
                    if (idx < 0) break;
                    var line = text[..idx].Trim();
                    sb.Clear();
                    sb.Append(text[(idx + 1)..]);
                    if (line.Length == 0) continue;
                    HandleLine(line, isStderr);
                }
            }
            var rest = sb.ToString().Trim();
            if (rest.Length > 0) HandleLine(rest, isStderr);
        }
        catch (OperationCanceledException) { }
        catch { /* 读取异常在进程退出事件中兜底 */ }
    }

    private void HandleLine(string line, bool isStderr)
    {
        OutputLine?.Invoke(this, line, isStderr);
        if (isStderr)
        {
            _log.Info($"[agent {Spec.DeviceName}] {line}");
            if (line.Contains("fetch token start"))
            {
                // 代理内部 HTTP 调用可能被终端安全环境拦截（本机实测会卡死在此步）
                _ = Task.Run(async () =>
                {
                    await Task.Delay(25_000);
                    if (State == TunnelState.Starting && !_stopping && !_tokenFetched)
                    {
                        StatusMessage = "代理内部 API 调用卡死（fetch token 超时）——" +
                                        "可能被终端安全客户端/代理 TUN 拦截，详见日志";
                        StateChanged?.Invoke(this);
                    }
                });
            }
            if (line.Contains("fetch token done")) _tokenFetched = true;
            if (line.Contains("handshake with cloud failed"))
            {
                StatusMessage = "云端握手失败: " + (line.Length > 120 ? line[..120] : line);
                StateChanged?.Invoke(this);
            }
            if (line.Contains("handshake done"))
            {
                StatusMessage = "隧道握手成功";
                StateChanged?.Invoke(this);
            }
            return;
        }
        var m = LocalServerRegex.Match(line);
        if (m.Success)
        {
            var value = m.Groups[1].Value.Trim();
            // 值可能是端口号，也可能是 host:port
            var portPart = value.Contains(':') ? value[(value.LastIndexOf(':') + 1)..] : value;
            if (int.TryParse(portPart, out var port))
            {
                LocalPort = port;
                SetState(TunnelState.Active, $"本地监听 127.0.0.1:{port}（首次连接触发隧道建立）");
            }
        }
        else if (line.StartsWith("error occured", StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = line.Length > 160 ? line[..160] : line;
            StateChanged?.Invoke(this);
        }
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        if (_stopping) { SetState(TunnelState.Stopped, "已停止"); return; }
        SetState(TunnelState.Failed, $"代理进程退出（code={SafeExitCode()}）");
    }

    private int SafeExitCode()
    {
        try { return _process?.ExitCode ?? -1; } catch { return -1; }
    }

    /// <summary>停止隧道：best-effort 关闭云端运维通道，再杀进程树。</summary>
    public async Task StopAsync(AliyunAgentClient? client)
    {
        if (State is TunnelState.Stopped or TunnelState.Stopping) return;
        _stopping = true;
        SetState(TunnelState.Stopping, "停止中…");

        try
        {
            if (client is not null)
            {
                // 3s 超时的 best-effort 关闭，失败不阻断
                var t = client.DisableRemoteDebugAsync(Spec.ProductKey, Spec.DeviceName);
                await Task.WhenAny(t, Task.Delay(3000));
            }
        }
        catch { }

        await KillAsync();
        SetState(TunnelState.Stopped, "已停止");
    }

    private async Task KillAsync()
    {
        try
        {
            _cts?.Cancel();
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(new CancellationTokenSource(3000).Token);
            }
        }
        catch { /* 进程可能已退出 */ }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await KillAsync();
        _process?.Dispose();
        GC.SuppressFinalize(this);
    }

    private static async Task<int> AllocateFreePortAsync(int preferred)
    {
        if (preferred > 0)
        {
            // 校验偏好端口可用
            try
            {
                var l = new TcpListener(IPAddress.Loopback, preferred);
                l.Start(); l.Stop();
                return preferred;
            }
            catch { }
        }
        // 从临时池取一个空闲端口
        var tmp = new TcpListener(IPAddress.Loopback, 0);
        tmp.Start();
        var port = ((IPEndPoint)tmp.LocalEndpoint).Port;
        tmp.Stop();
        return await Task.FromResult(port);
    }

    private void SetState(TunnelState state, string message)
    {
        State = state;
        StatusMessage = message;
        _log.Info($"隧道[{Spec.DeviceName}/{Spec.ServiceType}] {state}: {message}");
        StateChanged?.Invoke(this);
    }
}
