using BoxLink.Models;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Renci.SshNet;

namespace BoxLink.Services;

/// <summary>
/// 项目级隧道编排：开启运维通道 → 原生 SSH 隧道(SSH端口) → SSH 登录 → 按连接配置建立全部本地端口映射。
/// 端口转发优先用 Windows 自带 ssh.exe 子进程（-L 全端口，与手动验证过的稳定模式完全一致，
/// 避免 SSH.NET 多通道并发竞态导致的大流量崩溃）；密钥由 BoxLink 自动生成并注入设备，
/// 全程免密码。无 ssh.exe 时回退 SSH.NET ForwardedPortLocal。
/// 会话保活双层：ssh.exe ServerAlive(10s×120 容忍) + HTTP 流量探测，确保云端"空闲 15s 关会话"
/// 的阈值永不触发（原软件即靠持续保活活动实现长连接）；断开时自动重建链路，最多 5 次。
/// </summary>
public class ProjectTunnelRunner
{
    private readonly LogService _log;
    private readonly AliyunAgentClient _client;
    private readonly AliyunRpcClient _rpc;

    public NativeTunnelSession? Session { get; private set; }
    public SshClient? Ssh { get; private set; }
    private System.Threading.Timer? _keepAliveTimer;

    private ProjectProfile? _profile;
    private string _sshPassword = "";
    private CancellationToken _ct;
    private volatile bool _reconnecting;
    private volatile bool _stopping;
    private readonly Dictionary<ForwardRule, int> _fpFailCount = new();
    private DateTime _lastFpFailLog = DateTime.MinValue;
    private int _fpBurstCount;

    // ssh.exe 转发模式
    private volatile bool _sshExeMode;
    private Process? _sshProc;
    private string _sshExePath = "";
    private string _keyPath = "";
    private string _pubKey = "";
    private int _kaProbeIdx;

    // ssh.exe 输出尾部缓存（防管道阻塞 + 秒退诊断）
    private readonly object _procTailLock = new();
    private string _procTail = "";

    public string ProjectName { get; }

    /// <summary>SSH 隧道的本地端口（0 = 自动分配）。由启动前预分配（Settings.SshLocalPortStart 顺延），保证相对固定。</summary>
    public int SshLocalPort { get; set; }

    /// <summary>状态消息（UI 显示 + 日志）。</summary>
    public event Action<string>? StatusChanged;

    public ProjectTunnelRunner(string projectName, LogService log, AliyunAgentClient client)
    {
        ProjectName = projectName;
        _log = log;
        _client = client;
        _rpc = AppServices.CreateRpc();
    }

    private void Status(string msg)
    {
        // 项目日志只写文件（供排查），不进透传页 UI 日志流；UI 实时显示走
        // StatusChanged → 每行"日志"窗口（项目连接页）
        _log.InfoProject($"[{ProjectName}] {msg}");
        StatusChanged?.Invoke(msg);
    }

    /// <summary>
    /// 完整启动：解析设备 → 开运维通道 → SSH 隧道 → SSH 登录 → 逐条建立端口映射。
    /// 解析到的设备信息回写 profile。运行中断开后自动重连（见 ReconnectAsync）。
    /// </summary>
    public async Task StartAsync(ProjectProfile profile, string sshPassword, CancellationToken ct = default)
    {
        _profile = profile;
        _sshPassword = sshPassword;
        _ct = ct;
        _stopping = false;
        Status("开始启动");
        await ConnectOnceAsync(ct);
        StartKeepAlive();
    }

    /// <summary>单次完整链路：解析设备 → 运维通道 → 隧道 → SSH → 端口映射。</summary>
    private async Task ConnectOnceAsync(CancellationToken ct)
    {
        var profile = _profile!;

        // 1. 解析设备（地址列 = 设备名搜索关键字；多行地址取第一行）
        var keyword = (profile.Address ?? "").Split('\n')
            .Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? "";
        if (string.IsNullOrWhiteSpace(profile.ProductKey) || string.IsNullOrWhiteSpace(profile.DeviceName))
        {
            if (string.IsNullOrWhiteSpace(keyword) && string.IsNullOrWhiteSpace(profile.DeviceName))
                throw new Exception("未配置地址（设备名称搜索关键字）");
            var searchName = string.IsNullOrWhiteSpace(profile.DeviceName) ? keyword : profile.DeviceName;
            Status($"按设备名 '{searchName}' 搜索…");
            var r = await _client.GetDevicesAsync(null, 1, 50, searchName, ct);
            var dev = r.Devices.FirstOrDefault(d =>
                          string.Equals(d.DeviceName, searchName, StringComparison.OrdinalIgnoreCase))
                      ?? r.Devices.FirstOrDefault();
            if (dev is null)
                throw new Exception($"未找到名称包含 '{searchName}' 的设备，请到远程协助页确认设备名");
            profile.DeviceName = dev.DeviceName;
            profile.ProductKey = dev.ProductKey;
            Status($"已解析设备: {dev.DeviceName}（{dev.Status}）");
        }

        // 2. 开启运维通道（与原软件一致，best-effort）
        Status("开启运维通道…");
        await _client.EnableRemoteDebugAsync(profile.ProductKey, profile.DeviceName, ct);

        // 3. 原生 SSH 隧道（service_type=SSH；目标 IP/端口按项目配置——
        //    SSH主机 默认 127.0.0.1=设备本机，可指向网关同网段其他内网设备）
        var sshPort = profile.SshPort is >= 1 and <= 65535 ? profile.SshPort : 22;
        var sshHost = string.IsNullOrWhiteSpace(profile.SshHost) ? "127.0.0.1" : profile.SshHost.Trim();
        Status($"建立 SSH 隧道（设备侧 {sshHost}:{sshPort}）…");
        var session = new NativeTunnelSession(
            _log, _rpc, profile.ProductKey, profile.DeviceName,
            "SSH", "SSH", sshHost, sshPort, SshLocalPort);
        session.StatusChanged += m => Status($"[隧道] {m}");
        await session.StartAsync();
        Session = session;
        Status($"SSH 隧道就绪: 127.0.0.1:{session.LocalPort}");

        // 4. SSH 登录（经隧道）——端口转发优先 ssh.exe 子进程（稳定模式），失败回退 SSH.NET
        _sshExeMode = ExternalLauncher.FindWindowsSsh() is not null;
        if (_sshExeMode)
        {
            try
            {
                await ConnectForwardsViaSshExeAsync(session.LocalPort, profile, ct);
                return;
            }
            catch (Exception ex)
            {
                Status($"ssh.exe 转发模式失败，回退内置转发: {FirstLine(ex.Message)}");
                _sshExeMode = false;
            }
        }

        Status($"SSH 登录 {profile.SshUser}@127.0.0.1:{session.LocalPort} …");
        var conn = new ConnectionInfo("127.0.0.1", session.LocalPort, profile.SshUser,
            new PasswordAuthenticationMethod(profile.SshUser, _sshPassword))
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
        var ssh = new SshClient(conn)
        {
            // SSH 层 keepalive（仅上行帧）；主要保活靠下方"真实流量"定时器
            KeepAliveInterval = TimeSpan.FromSeconds(10),
            ConnectionInfo = { RetryAttempts = 2 },
        };
        // SSH.NET 的 banner/KEX/认证阶段无内部整体超时：云端会话挂起时会无限等待。
        // 加 35s 整体超时，超时报明确错误。
        await Task.Run(() => ssh.Connect(), ct).WaitAsync(TimeSpan.FromSeconds(35), ct);
        if (!ssh.IsConnected)
        {
            try { ssh.Dispose(); } catch { }
            throw new Exception("SSH 登录失败（检查 SSH 用户/密码）");
        }
        Ssh = ssh;
        Status("SSH 已连接");

        // 5. 逐条建立本地端口映射（绑定端口已在启动前预分配：被占用时换临时端口）
        var enabled = profile.Forwards.Where(f => f.Enabled && f.LocalPort > 0 && f.RemotePort > 0).ToList();
        if (enabled.Count == 0)
            throw new Exception("无启用的端口映射，请先配置");
        var ok = 0;
        var errs = new List<string>();
        BoundForwards.Clear();
        _fpFailCount.Clear();
        foreach (var f in enabled)
        {
            // 预分配端口（未指定则用配置端口）；绑定失败时再换端口重试
            var bindPort = BindPorts.TryGetValue(f, out var pre) ? pre : f.LocalPort;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (attempt > 0)
                    {
                        bindPort = FindFreePort(LocalPortScanStart);
                        Status($"端口绑定失败，改用临时端口 {bindPort} 重试");
                    }
                    var fp = new ForwardedPortLocal("127.0.0.1", (uint)bindPort, f.RemoteHost, (uint)f.RemotePort);
                    fp.Exception += (_, e) =>
                    {
                        // 设备侧 direct-tcpip 失败：单端口失败=设备侧服务未监听（连续 3 次自动暂停该映射）；
                        // 2 秒内全体映射同时失败=SSH 会话/网络中断（随后自动重连接管）——合并提示避免刷屏
                        var count = _fpFailCount.TryGetValue(f, out var c0) ? c0 + 1 : 1;
                        _fpFailCount[f] = count;
                        var now = DateTime.UtcNow;
                        var burst = (now - _lastFpFailLog).TotalMilliseconds < 2000;
                        _lastFpFailLog = now;
                        if (burst)
                        {
                            _fpBurstCount++;
                            return;
                        }
                        var burstNote = _fpBurstCount > 0
                            ? $"（此前 {_fpBurstCount} 个映射同时失败——会话中断，自动重连中）"
                            : "";
                        _fpBurstCount = 0;
                        if (count >= 3 && fp.IsStarted)
                        {
                            try { fp.Stop(); } catch { }
                            Status($"映射 {f.Name} (127.0.0.1:{bindPort}) 已自动暂停——设备侧 {f.RemoteHost}:{f.RemotePort} 连续失败 {count} 次（服务未启动？）。重新启动项目可恢复{burstNote}");
                        }
                        else
                        {
                            Status($"设备侧 {f.RemoteHost}:{f.RemotePort} ({f.Name}) 连接失败（第 {count} 次）——该端口设备上可能没有服务在监听{burstNote}");
                        }
                    };
                    ssh.AddForwardedPort(fp);
                    fp.Start();
                    ok++;
                    BoundForwards[f] = bindPort;
                    var tag = bindPort != f.LocalPort ? " [临时端口]" : "";
                    Status($"映射 127.0.0.1:{bindPort} → {f.RemoteHost}:{f.RemotePort} ({f.Name}){tag}");
                    break;
                }
                catch (Exception ex)
                {
                    if (attempt == 2)
                    {
                        errs.Add($"映射 {f.Name}:{bindPort} 失败: {FirstLine(ex.Message)}");
                        Status($"映射 127.0.0.1:{bindPort} 失败: {FirstLine(ex.Message)}");
                    }
                }
            }
        }
        if (ok == 0)
            throw new Exception("所有端口映射均失败：" + string.Join("；", errs.Take(3)));
        Status($"完成：{ok}/{enabled.Count} 个端口映射已建立");
    }

    /// <summary>
    /// ssh.exe 转发模式：自动生成密钥 → 注入设备 authorized_keys（一次性，免密）→
    /// 启动 ssh.exe -N -L 全端口子进程（与手动验证过的稳定命令完全一致）。
    /// </summary>
    private async Task ConnectForwardsViaSshExeAsync(int tunnelPort, ProjectProfile profile, CancellationToken ct)
    {
        var enabled = profile.Forwards.Where(f => f.Enabled && f.LocalPort > 0 && f.RemotePort > 0).ToList();
        if (enabled.Count == 0)
            throw new Exception("无启用的端口映射，请先配置");

        EnsureKeyPair();

        // 注入公钥（一次性；SSH.NET 密码登录仅用于此，随后断开）
        Status("注入 SSH 密钥（首次连接自动执行）…");
        using (var ssh = new SshClient(new ConnectionInfo("127.0.0.1", tunnelPort, profile.SshUser,
            new PasswordAuthenticationMethod(profile.SshUser, _sshPassword)) { Timeout = TimeSpan.FromSeconds(25) }))
        {
            await Task.Run(() => ssh.Connect(), ct).WaitAsync(TimeSpan.FromSeconds(35), ct);
            if (!ssh.IsConnected) throw new Exception("SSH 登录失败（检查 SSH 用户/密码）");
            var pub = _pubKey.Replace("'", "");
            var cmd = ssh.RunCommand(
                "mkdir -p ~/.ssh && chmod 700 ~/.ssh && touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && " +
                $"(grep -qsF '{pub}' ~/.ssh/authorized_keys || echo '{pub}' >> ~/.ssh/authorized_keys)");
            if (cmd.ExitStatus != 0)
                throw new Exception($"密钥注入失败: {FirstLine(cmd.Error ?? cmd.Result)}（设备可能禁止 authorized_keys）");
            ssh.Disconnect();
        }

        // 启动 ssh.exe -N -L 全端口。
        // ServerAliveInterval=10：实测云端会关闭"无数据流量 >15s"的会话（用户日志铁证：空闲 15s 死、
        // 活跃 103s 存活），必须保持 <15s 的上下行流量——手动命令 interval=30 能活是因为挂在原软件
        // 代理（自带云端保活）上，我们的原生隧道必须自己产生流量。
        // ServerAliveCountMax=120：容忍度 20 分钟（对齐用户手动命令的防误杀思路），瞬时抖动不杀进程；
        // 真断开由看门狗（60s 无下行）主动断开触发自动重连。
        var args = new List<string>
        {
            "-i", _keyPath,
            "-o", "BatchMode=yes",
            "-o", "StrictHostKeyChecking=no",
            "-o", "UserKnownHostsFile=NUL",
            "-o", "ServerAliveInterval=10",
            "-o", "ServerAliveCountMax=120",
            "-o", "ExitOnForwardFailure=yes",
            "-N",
        };
        BoundForwards.Clear();
        _fpFailCount.Clear();
        foreach (var f in enabled)
        {
            var bindPort = BindPorts.TryGetValue(f, out var pre) ? pre : f.LocalPort;
            args.Add("-L");
            args.Add($"127.0.0.1:{bindPort}:{f.RemoteHost}:{f.RemotePort}");
            BoundForwards[f] = bindPort;
        }
        args.Add("-p"); args.Add(tunnelPort.ToString());
        args.Add($"{profile.SshUser}@127.0.0.1");

        var psi = new ProcessStartInfo(_sshExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        _sshProc = Process.Start(psi) ?? throw new Exception("ssh.exe 启动失败");

        // 关键：持续排空 ssh.exe 的 stdout/stderr。ssh.exe 对"设备侧端口无服务"等转发失败
        // 会向 stderr 写错误行（如 channel open failed），而管道缓冲区仅约 4KB——若不读取，
        // 写满后 ssh.exe 将永久阻塞：进程存活但不再转发，表现正是"显示运行中、无日志、访问无响应"。
        lock (_procTailLock) { _procTail = ""; }
        _sshProc.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendProcTail(e.Data); };
        _sshProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendProcTail("[ssh] " + e.Data); };
        _sshProc.BeginOutputReadLine();
        _sshProc.BeginErrorReadLine();

        // 等 1.5s 确认未立即退出（认证失败/端口被占会秒退）
        await Task.Delay(1500, ct);
        if (_sshProc.HasExited)
        {
            string err;
            lock (_procTailLock) { err = _procTail.TrimEnd(); }
            throw new Exception($"ssh.exe 退出(code={_sshProc.ExitCode}): {FirstLine(err)}");
        }
        _sshProc.Exited += (_, _) => { if (!_stopping) Status("ssh.exe 进程已退出"); };

        // 探测本地监听确认映射可用
        var probeOk = 0;
        foreach (var f in enabled)
        {
            var bindPort = BoundForwards[f];
            try
            {
                using var tc = new TcpClient();
                using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
                link.CancelAfter(800);
                await tc.ConnectAsync(IPAddress.Loopback, bindPort, link.Token);
                probeOk++;
                var tag = bindPort != f.LocalPort ? " [临时端口]" : "";
                Status($"映射 127.0.0.1:{bindPort} → {f.RemoteHost}:{f.RemotePort} ({f.Name}){tag}");
            }
            catch
            {
                Status($"映射 127.0.0.1:{bindPort} ({f.Name}) 本地监听未确认（进程仍在，可继续使用）");
            }
        }
        if (probeOk == 0)
            throw new Exception("所有端口映射均未建立（ssh.exe 仍存活但本地无监听）");
        Status($"完成：{probeOk}/{enabled.Count} 个端口映射已建立（ssh.exe 稳定模式，PID={_sshProc.Id}）");
    }

    /// <summary>生成/复用 BoxLink 专用 RSA 密钥（PEM 格式兼容设备 dropbear/openssh；文件锁 ACL 仅当前用户）。</summary>
    private void EnsureKeyPair()
    {
        _sshExePath = ExternalLauncher.FindWindowsSsh()!;
        var keygen = Path.Combine(Path.GetDirectoryName(_sshExePath)!, "ssh-keygen.exe");
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
        Directory.CreateDirectory(dir);
        _keyPath = Path.Combine(dir, "ssh_key");
        if (!File.Exists(_keyPath))
        {
            var kg = Process.Start(new ProcessStartInfo(keygen)
            {
                UseShellExecute = false, CreateNoWindow = true,
            });
            foreach (var a in new[] { "-t", "rsa", "-b", "3072", "-m", "PEM", "-N", "", "-q", "-f", _keyPath })
                kg!.StartInfo.ArgumentList.Add(a);
            kg!.Start();
            if (!kg.WaitForExit(20000)) { try { kg.Kill(); } catch { } throw new Exception("ssh-keygen 生成密钥超时"); }
            if (!File.Exists(_keyPath)) throw new Exception("ssh-keygen 生成密钥失败");
            // 锁定私钥 ACL（Windows OpenSSH 会拒绝"过开放"的私钥）
            try
            {
                var icacls = Process.Start(new ProcessStartInfo("icacls.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                });
                foreach (var a in new[] { _keyPath, "/inheritance:r", "/grant:r", $"{Environment.UserName}:F" })
                    icacls!.StartInfo.ArgumentList.Add(a);
                icacls!.Start();
                icacls.WaitForExit(5000);
            }
            catch { }
        }
        _pubKey = File.ReadAllText(_keyPath + ".pub").Trim();
    }

    /// <summary>缓存 ssh.exe 输出尾部（最多约 4KB，供秒退诊断）。</summary>
    private void AppendProcTail(string line)
    {
        lock (_procTailLock)
        {
            _procTail = (_procTail.Length > 4096 ? _procTail[1024..] : _procTail) + line + Environment.NewLine;
        }
    }

    /// <summary>
    /// 保活定时器（10s 一个 tick）。目标：会话永不进入"无流量 15s"状态（实测云端空闲 15s 即关会话）。
    /// 流量来源双层：① ssh.exe ServerAlive(10s 间隔×120 次容忍) ② 下述 HTTP 流量探测，交织后约 5s/次。
    /// 探测只产生流量、不做失败判定（失败=设备侧服务未启动，与链路无关，静默忽略）。
    /// 死亡检测：进程退出 → 自动重连。SSH.NET 回退模式用 true 命令保活 + IsConnected 检测。
    /// </summary>
    private void StartKeepAlive()
    {
        _keepAliveTimer = new System.Threading.Timer(_ =>
        {
            if (_stopping || _reconnecting) return;

            if (_sshExeMode)
            {
                var proc = _sshProc;
                if (proc is null || proc.HasExited)
                {
                    TriggerReconnect("ssh.exe 进程已退出，自动重连");
                    return;
                }

                // 纯流量探测：轮换 Web 映射端口发真实 HTTP HEAD（与早期稳定版一致）
                var webFwds = BoundForwards
                    .Where(kv => kv.Key.Name.Contains("Web", StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Value).ToList();
                var candidates = webFwds.Count > 0
                    ? webFwds : BoundForwards.Values.ToList();
                if (candidates.Count == 0) return;
                var kPort = candidates[_kaProbeIdx++ % candidates.Count];
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var tc = new TcpClient();
                        using var link = CancellationTokenSource.CreateLinkedTokenSource();
                        link.CancelAfter(3000);
                        await tc.ConnectAsync(IPAddress.Loopback, kPort, link.Token);
                        var s = tc.GetStream();
                        var req = System.Text.Encoding.ASCII.GetBytes(
                            "HEAD / HTTP/1.0\r\nHost: 127.0.0.1\r\nUser-Agent: BoxLink-KeepAlive\r\n\r\n");
                        await s.WriteAsync(req, 0, req.Length, link.Token);
                        await s.FlushAsync();
                        // 读一小段响应（真实下行流量），超时忽略——失败不影响任何判定
                        var buf = new byte[512];
                        try { await s.ReadAsync(buf, 0, buf.Length, link.Token); } catch { }
                        tc.Close();
                    }
                    catch { }
                });
                return;
            }

            var live = Ssh;
            if (live is null) return;
            if (!live.IsConnected)
            {
                // SSH 会话已死（云端释放/运维通道闪断/网络抖动）：自动重连整条链路
                try { _keepAliveTimer?.Dispose(); } catch { }
                _ = ReconnectAsync();
                return;
            }
            try
            {
                using var c = live.CreateCommand("true");
                c.Execute();
            }
            catch (Exception ex)
            {
                _log.Info($"[{ProjectName}] 保活异常: {FirstLine(ex.Message)}");
            }
        }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    /// <summary>健康检查发现异常：触发整链路自动重连（幂等：重连中忽略）。</summary>
    private void TriggerReconnect(string reason)
    {
        if (_stopping || _reconnecting) return;
        Status(reason);
        _ = ReconnectAsync();
    }

    /// <summary>自动重连：重建隧道 + SSH + 全部端口映射，最多 5 次，间隔 3s。成功后恢复保活。</summary>
    private async Task ReconnectAsync()
    {
        if (_reconnecting || _stopping) return;
        _reconnecting = true;
        try
        {
            // 停掉旧保活定时器（避免重连多次后定时器累积、探测翻倍）
            try { _keepAliveTimer?.Dispose(); } catch { }
            _keepAliveTimer = null;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                if (_stopping) return;
                try
                {
                    Status($"SSH 会话断开，自动重连（第 {attempt} 次）…");
                    try { Ssh?.Disconnect(); } catch { }
                    try { Ssh?.Dispose(); } catch { }
                    Ssh = null;
                    if (_sshProc is not null)
                    {
                        try { _sshProc.Kill(true); } catch { }
                        _sshProc.Dispose();
                        _sshProc = null;
                    }
                    if (Session is not null) { try { await Session.StopAsync(); } catch { } Session = null; }

                    await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None);
                    if (_stopping) return;

                    await ConnectOnceAsync(_ct);
                    Status($"自动重连成功，端口映射已恢复");
                    StartKeepAlive();
                    return;
                }
                catch (Exception ex)
                {
                    Status($"重连失败: {FirstLine(ex.Message)}");
                    if (attempt == 5)
                    {
                        // 清理残留监听/进程/会话（否则僵尸监听一直占用隧道端口和映射端口）
                        await StopAsync();
                        Status($"连续 5 次自动重连失败，已停止重试——请手动重新启动（检查设备在线/运维通道状态）");
                    }
                    else
                        await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None);
                }
            }
        }
        finally
        {
            _reconnecting = false;
        }
    }

    /// <summary>临时端口扫描起始值（避开常用服务端口区间）。</summary>
    public const int LocalPortScanStart = 21000;

    /// <summary>预分配的绑定端口（key=ForwardRule 引用）。启动前由调用方决定；未指定的用配置端口。</summary>
    public Dictionary<ForwardRule, int> BindPorts { get; } = new();

    /// <summary>本次启动中每条 ForwardRule 实际绑定的本地端口（临时端口替换后与配置不同）。</summary>
    public Dictionary<ForwardRule, int> BoundForwards { get; } = new();

    /// <summary>检测本地回环端口是否空闲。</summary>
    public static bool IsPortFree(int port)
    {
        try
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从 start 起向上找一个空闲且不在 avoid 集合中的端口。</summary>
    public static int FindFreePort(int start, ISet<int>? avoid = null)
    {
        for (int p = start; p < 65000; p++)
        {
            if (avoid is not null && avoid.Contains(p)) continue;
            if (IsPortFree(p)) return p;
        }
        throw new Exception("未找到空闲的临时端口");
    }

    /// <summary>停止：断开 SSH/转发进程与隧道；是否顺带关闭运维通道由调用方决定。</summary>
    public async Task StopAsync()
    {
        _stopping = true;
        try { _keepAliveTimer?.Dispose(); } catch { }
        _keepAliveTimer = null;
        if (_sshProc is not null)
        {
            try { _sshProc.Kill(true); } catch { }
            _sshProc.Dispose();
            _sshProc = null;
        }
        try { Ssh?.Disconnect(); } catch { }
        try { Ssh?.Dispose(); } catch { }
        Ssh = null;
        if (Session is not null)
        {
            await Session.StopAsync();
            Session = null;
        }
        Status("已停止");
    }

    /// <summary>终端访问方式：ssh.exe 模式返回密钥路径（外部免密终端）；否则返回 SSH.NET 会话（内嵌窗口）。</summary>
    public (int TunnelPort, string? KeyPath, SshClient? Ssh) GetTerminalAccess() =>
        (_sshExeMode ? Session?.LocalPort ?? 0 : Session?.LocalPort ?? 0,
         _sshExeMode ? _keyPath : null,
         _sshExeMode ? null : Ssh);

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
