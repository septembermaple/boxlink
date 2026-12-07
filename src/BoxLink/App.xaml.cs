using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using BoxLink.Services;

namespace BoxLink;

/// <summary>组合根：单实例互斥、--probe 无头自检、全局异常兜底。</summary>
public partial class App : Application
{
    private static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppServices.Init();

        // 全局异常兜底
        DispatcherUnhandledException += (_, args) =>
        {
            AppServices.Log.Error($"UI 未处理异常: {args.Exception.Message}");
            MessageBox.Show(args.Exception.Message, "BoxLink 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // --probe 无头自检模式
        // 注意：OnStartup 阶段 Dispatcher 未运行，直接 GetResult() 会死锁，必须丢到线程池执行
        if (e.Args.Contains("--probe"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Task.Run(() => RunProbeAsync()).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // --tunnel-test pk dn svcType svcIp svcPort：无头隧道实测
        if (e.Args.Length >= 3 && e.Args[0] == "--tunnel-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // OnStartup 阶段 Dispatcher 未运行，必须丢线程池避免 await 死锁
            Task.Run(() => RunTunnelTestAsync(e.Args)).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // --api-test action "P1=V1;P2=V2"：直接用 C# RPC 客户端调任意接口，结果写文件
        if (e.Args.Length >= 2 && e.Args[0] == "--api-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Task.Run(() => RunApiTestAsync(e.Args[1], e.Args.Length > 2 ? e.Args[2] : "")).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // --gitee-test：无头验证 Gitee 文档抓取与表格解析（WebView2 需 STA + Dispatcher）
        if (e.Args.Length >= 1 && e.Args[0] == "--gitee-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunGiteeTest();
            Shutdown(0);
            return;
        }

        // --ssh-test user password [keyword] [sshPort=22] [testPort=80]：
        // 对照排查：直连隧道(明文/无SSH) vs SSH转发(明文/TLS)，结果写 %APPDATA%\BoxLink\ssh-test-result.txt
        if (e.Args.Length >= 3 && e.Args[0] == "--ssh-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Task.Run(() => RunSshTestAsync(e.Args)).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // 单实例
        _mutex = new Mutex(true, "BoxLink_SingleInstance_Mutex", out var isNew);
        if (!isNew)
        {
            MessageBox.Show("BoxLink 已在运行。", "BoxLink", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }

        base.OnStartup(e);
    }

    /// <summary>
    /// 无头自检：读配置 → 调 QueryProductList → 写结果文件（WinExe 无控制台 stdout）。
    /// 结果文件: %APPDATA%\BoxLink\probe-result.txt；退出码 0=成功，2=失败（供脚本断言）。
    /// </summary>
    private static async Task RunProbeAsync()
    {
        var lines = new List<string>();
        try
        {
            var s = AppServices.Config.Settings;
            if (string.IsNullOrWhiteSpace(s.AccessKeyId))
            {
                lines.Add("[probe] 配置中无 AccessKeyId，请先在 GUI 保存设置");
                Environment.ExitCode = 2;
            }
            else
            {
                var client = AppServices.CreateClient();
                var products = await client.GetProductsAsync();
                lines.Add($"[probe] OK, 产品数: {products.Count}");
                foreach (var p in products.Take(20))
                {
                    lines.Add($"[probe] {p.ProductKey}  {p.ProductName}");
                }
                if (products.Count > 20) lines.Add($"[probe] ...（其余 {products.Count - 20} 个省略）");
                Environment.ExitCode = 0;
            }
        }
        catch (Exception ex)
        {
            lines.Add("[probe] FAIL: " + ex.Message);
            Environment.ExitCode = 2;
        }
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
            Directory.CreateDirectory(dir);
            await File.WriteAllLinesAsync(Path.Combine(dir, "probe-result.txt"), lines);
        }
        catch { }
        try { Console.WriteLine(string.Join(Environment.NewLine, lines)); } catch { }
    }

    /// <summary>API 调试：--api-test Action "K1=V1;K2=V2"，响应写 %APPDATA%\BoxLink\api-test-result.txt。
    /// action 支持 "central:ActionName" 前缀 → 走 iot.aliyuncs.com 中央端点（内部 API）。</summary>
    private static async Task RunApiTestAsync(string action, string paramStr)
    {
        var region = AppServices.Config.Settings.Region;
        if (action.StartsWith("central:", StringComparison.OrdinalIgnoreCase))
        {
            action = action["central:".Length..];
            region = "central";
        }
        var lines = new List<string> { $"[api-test] {action} params={paramStr} region={region}" };
        try
        {
            var rpc = new Services.AliyunRpcClient(
                AppServices.Log, AppServices.Config.Settings.AccessKeyId,
                AppServices.Config.GetSecret(), region);
            var biz = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(paramStr))
            {
                foreach (var kv in paramStr.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var i = kv.IndexOf('=');
                    if (i > 0) biz[kv[..i].Trim()] = kv[(i + 1)..].Trim();
                }
            }
            var root = await rpc.CallAsync(action, biz);
            lines.Add("[api-test] OK:");
            lines.Add(root.GetRawText());
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        {
            lines.Add("[api-test] FAIL: " + ex.Message);
            Environment.ExitCode = 2;
        }
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
        Directory.CreateDirectory(dir);
        await File.WriteAllLinesAsync(Path.Combine(dir, "api-test-result.txt"), lines);
    }

    /// <summary>
    /// --ssh-test user password [keyword] [sshPort=22] [testPort=80] [waitSec=0]
    /// 对照排查 SSH 转发链路：
    /// A. 直连隧道（不经 SSH，service_type=HTTP）明文探测 → 判定设备侧该端口协议
    /// B. SSH 转发（ForwardedPortLocal）明文探测（立即）
    /// D. 等待 waitSec 秒后再明文探测（模拟启动后延迟点击"无痕打开"，验证空闲超时）
    /// </summary>
    private static async Task RunSshTestAsync(string[] args)
    {
        var lines = new List<string>();
        void L(string s) { lines.Add(s); try { Console.WriteLine(s); } catch { } }
        // 中继帧级日志引入结果输出（前置+主会话都打帧日志）
        AppServices.Log.LineAdded += line => { if (line.Contains("[frame")) lines.Add("  " + line); };
        try
        {
            var user = args[1];
            var pass = args[2];
            var keyword = args.Length > 3 ? args[3] : user;
            int sshPort = args.Length > 4 && int.TryParse(args[4], out var sp) ? sp : 22;
            int testPort = args.Length > 5 && int.TryParse(args[5], out var tp) ? tp : 80;
            int waitSec = args.Length > 6 && int.TryParse(args[6], out var ws) ? ws : 0;
            var preKeyword = args.Length > 7 ? args[7] : "";
            var preUser = args.Length > 8 ? args[8] : user;
            var prePass = args.Length > 9 ? args[9] : pass;

            var api = AppServices.CreateClient();
            var rpc = AppServices.CreateRpc();
            L($"[ssh-test] 搜索设备: '{keyword}'");
            var r = await api.GetDevicesAsync(null, 1, 10, keyword);
            var dev = r.Devices.FirstOrDefault(d => d.DeviceName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                      ?? r.Devices.FirstOrDefault();
            if (dev is null) throw new Exception($"未找到设备 '{keyword}'");
            var pk = dev.ProductKey;
            var dn = dev.DeviceName;
            L($"[ssh-test] 设备 {dn}（{pk}） sshPort={sshPort} testPort={testPort} waitSec={waitSec} pre='{preKeyword}'");

            // 前置会话：模拟另一项目已在运行（建立 SSH 会话 + 真实流量保活）
            Renci.SshNet.SshClient? preSsh = null;
            Services.NativeTunnelSession? preSession = null;
            System.Threading.Timer? preKeepAlive = null;
            if (!string.IsNullOrWhiteSpace(preKeyword))
            {
                var r2 = await api.GetDevicesAsync(null, 1, 10, preKeyword);
                var preDev = r2.Devices.FirstOrDefault(d => d.DeviceName.Contains(preKeyword, StringComparison.OrdinalIgnoreCase))
                             ?? r2.Devices.FirstOrDefault();
                if (preDev is null) throw new Exception($"未找到前置设备 '{preKeyword}'");
                await api.EnableRemoteDebugAsync(preDev.ProductKey, preDev.DeviceName);
                preSession = new Services.NativeTunnelSession(AppServices.Log, rpc, preDev.ProductKey, preDev.DeviceName,
                    "SSH", "SSH", "127.0.0.1", sshPort, 0);
                preSession.FrameLog = true;
                preSession.LogTag = ":PRE";
                await preSession.StartAsync();
                var preConn = new Renci.SshNet.ConnectionInfo("127.0.0.1", preSession.LocalPort, preUser,
                    new Renci.SshNet.PasswordAuthenticationMethod(preUser, prePass))
                { Timeout = TimeSpan.FromSeconds(25) };
                preSsh = new Renci.SshNet.SshClient(preConn) { KeepAliveInterval = TimeSpan.FromSeconds(10) };
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                await Task.Run(() => preSsh.Connect()).WaitAsync(TimeSpan.FromSeconds(35));
                L($"[ssh-test] 前置会话 {preDev.DeviceName}: IsConnected={preSsh.IsConnected} ({sw2.ElapsedMilliseconds}ms)");
                if (!preSsh.IsConnected) throw new Exception("前置会话 SSH 登录失败");
                preKeepAlive = new System.Threading.Timer(_ =>
                {
                    try
                    {
                        if (preSsh!.IsConnected)
                        {
                            using (var c = preSsh.CreateCommand("true")) c.Execute();
                        }
                        else
                        {
                            lines.Add("[ssh-test] 前置会话已断开（被云端踢掉？）");
                        }
                    }
                    catch (Exception ex) { lines.Add($"[ssh-test] 前置保活异常: {ex.Message}"); }
                }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
            }

            await api.EnableRemoteDebugAsync(pk, dn);

            // A. 直连隧道（不经 SSH）
            var s1 = new Services.NativeTunnelSession(AppServices.Log, rpc, pk, dn, "HTTP", "HTTP", "127.0.0.1", testPort, 0);
            await s1.StartAsync();
            var rA = await ProbeLocalAsync(s1.LocalPort, tls: false);
            L($"[ssh-test] A 直连隧道(不经SSH) 明文探测 :{testPort} → {rA}");
            await s1.StopAsync();

            // B/D. SSH 转发
            var s2 = new Services.NativeTunnelSession(AppServices.Log, rpc, pk, dn, "SSH", "SSH", "127.0.0.1", sshPort, 0);
            s2.FrameLog = true;
            s2.LogTag = ":MAIN";
            await s2.StartAsync();
            L($"[ssh-test] SSH 隧道就绪 127.0.0.1:{s2.LocalPort}，登录 {user}…");
            var conn = new Renci.SshNet.ConnectionInfo("127.0.0.1", s2.LocalPort, user,
                new Renci.SshNet.PasswordAuthenticationMethod(user, pass))
            { Timeout = TimeSpan.FromSeconds(25) };
            var ssh = new Renci.SshNet.SshClient(conn)
            {
                // 必须在 Connect 前设置（timer 在连接时启动，之后改值无效）；
                // 云端会话空闲超时约 20s，keepalive 间隔必须显著小于该值
                KeepAliveInterval = TimeSpan.FromSeconds(10),
            };
            ssh.ErrorOccurred += (_, e) => L($"[ssh-test] SSH事件: {e.Exception?.Message ?? e.ToString()}");
            var swConn = System.Diagnostics.Stopwatch.StartNew();
            await Task.Run(() => ssh.Connect()).WaitAsync(TimeSpan.FromSeconds(35));
            L($"[ssh-test] SSH 登录: IsConnected={ssh.IsConnected} KeepAlive=10s(Connect前) 耗时={swConn.ElapsedMilliseconds}ms");
            if (!ssh.IsConnected) throw new Exception("SSH 登录失败");

            const int fwdLocal = 19080;
            var fp = new Renci.SshNet.ForwardedPortLocal("127.0.0.1", (uint)fwdLocal, "127.0.0.1", (uint)testPort);
            ssh.AddForwardedPort(fp);
            fp.Start();
            L($"[ssh-test] ForwardedPortLocal 127.0.0.1:{fwdLocal} → 127.0.0.1:{testPort} started={fp.IsStarted}");

            var rB = await ProbeLocalAsync(fwdLocal, tls: false);
            L($"[ssh-test] B SSH转发 明文探测(立即) :{testPort} → {rB}");

            if (waitSec > 0)
            {
                for (int t = 10; t <= waitSec; t += 10)
                {
                    await Task.Delay(10000);
                    if (!ssh.IsConnected) { L($"[ssh-test]   [{t}s] 已断开"); break; }
                    // 真实流量保活验证：exec "true" 产生上下行（sshd 正常响应 → 云端有下行）
                    try
                    {
                        await Task.Run(() =>
                        {
                            using var c = ssh.CreateCommand("true");
                            c.Execute();
                        });
                    }
                    catch (Exception ex) { L($"[ssh-test]   [{t}s] 保活命令异常: {ex.Message}"); }
                    if (t % 30 == 0) L($"[ssh-test]   [{t}s] IsConnected={ssh.IsConnected}（真实流量保活中）");
                }
                var rD = await ProbeLocalAsync(fwdLocal, tls: false);
                L($"[ssh-test] D SSH转发 明文探测(空闲{waitSec}s后) :{testPort} → {rD}");
                L($"[ssh-test] 空闲后 SSH 连接状态: IsConnected={ssh.IsConnected}");
            }

            fp.Stop();
            ssh.Disconnect();
            await s2.StopAsync();

            if (preKeepAlive is not null) { try { await preKeepAlive.DisposeAsync(); } catch { } }
            if (preSsh is not null) { try { preSsh.Disconnect(); } catch { } }
            if (preSession is not null) { try { await preSession.StopAsync(); } catch { } }

            L("[ssh-test] 判定提示：A 明文 HTTP/* = 设备端口是 http；B 正常说明 SSH 转发可用；" +
              "B 正常而 D 异常 = 空闲超时导致云端会话/SSH 断开（需保活）。");
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        {
            L("[ssh-test] FAIL: " + ex.Message);
            Environment.ExitCode = 2;
        }
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
        Directory.CreateDirectory(dir);
        await File.WriteAllLinesAsync(Path.Combine(dir, "ssh-test-result.txt"), lines);
    }

    /// <summary>向本地映射端口发明文 HTTP 探测请求并按响应类型归类（明文 HTTP / TLS 记录 / 无响应）。</summary>
    private static async Task<string> ProbeLocalAsync(int localPort, bool tls = false)
    {
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync("127.0.0.1", localPort);
            var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: 127.0.0.1\r\n\r\n");
            var stream = tcp.GetStream();
            await stream.WriteAsync(req);
            await stream.FlushAsync();
            var ms = await ReadProbeAsync(stream);
            var data = ms.ToArray();
            if (data.Length == 0) return "0 字节（连接被关闭/无响应）";
            var head = string.Join(" ", data.Take(8).Select(b => b.ToString("X2")));
            if (data[0] == 0x15 || data[0] == 0x16)
                return $"TLS 记录 {data.Length}B（疑似 https 服务）head={head}";
            var text = System.Text.Encoding.UTF8.GetString(data);
            var oneLine = text.Replace("\r", "").Replace("\n", " | ");
            if (oneLine.Length > 220) oneLine = oneLine[..220] + "…";
            return $"{data.Length}B head={head} text=\"{oneLine}\"";
        }
        catch (Exception ex)
        {
            return "异常: " + ex.Message;
        }
    }

    private static async Task<System.IO.MemoryStream> ReadProbeAsync(System.IO.Stream stream)
    {
        var ms = new System.IO.MemoryStream();
        var buf = new byte[4096];
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && ms.Length == 0)
        {
            if (stream is System.Net.Sockets.NetworkStream ns && !ns.DataAvailable)
            {
                await Task.Delay(200);
                continue;
            }
            var n = await stream.ReadAsync(buf);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
        }
        return ms;
    }

    /// <summary>--gitee-test：无头抓取维护资料文档并解析项目表格，结果写 %APPDATA%\BoxLink\gitee-test-result.txt。</summary>
    private static void RunGiteeTest()
    {
        var lines = new List<string>();
        var t = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var infos = await AppServices.Gitee.FetchProjectsAsync(msg => lines.Add($"[gitee] {sw.Elapsed.TotalSeconds:F1}s {msg}"));
                    lines.Add($"[gitee-test] 解析项目数: {infos.Count}");
                    foreach (var i in infos.Take(30))
                        lines.Add($"  {i.Name,-24} addr={i.Address,-30} jet={i.Jetlinks,-10} ver={i.LocalVersion,-14} upd={i.UpdatedAt}");
                    if (infos.Count > 30) lines.Add($"  …（其余 {infos.Count - 30} 个省略）");
                    Environment.ExitCode = infos.Count > 0 ? 0 : 2;
                }
                catch (Exception ex)
                {
                    lines.Add("[gitee-test] FAIL: " + ex.Message);
                    Environment.ExitCode = 2;
                }
                finally
                {
                    var dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
                    Directory.CreateDirectory(dir);
                    await File.WriteAllLinesAsync(Path.Combine(dir, "gitee-test-result.txt"), lines);
                    dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                }
            });
            System.Windows.Threading.Dispatcher.Run();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromMinutes(3));
        if (t.IsAlive)
        {
            lines.Add("[gitee-test] 超时（3 分钟未完成，可能需要登录）");
            Environment.ExitCode = 3;
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
            Directory.CreateDirectory(dir);
            try { File.WriteAllLines(Path.Combine(dir, "gitee-test-result.txt"), lines); } catch { }
            try { Environment.Exit(3); } catch { }
        }
    }

    /// <summary>
    /// 无头隧道实测：--tunnel-test pk dn svcType svcIp svcPort。
    /// 建原生隧道 → 本地端口发 HTTP 请求 → 把响应写结果文件。退出码 0=收到数据，2=失败。
    /// </summary>
    private static async Task RunTunnelTestAsync(string[] args)
    {
        var lines = new List<string>();
        void L(string s) { lines.Add(s); try { Console.WriteLine(s); } catch { } }
        try
        {
            var pk = args[1];
            var dn = args[2];
            var svcType = args.Length > 3 ? args[3] : "HTTP";
            var svcIp = args.Length > 4 ? args[4] : "127.0.0.1";
            var svcPort = args.Length > 5 ? int.Parse(args[5]) : 80;

            AppServices.Agent.EnsureAgentExtracted();
            var rpc = new Services.AliyunRpcClient(
                AppServices.Log, AppServices.Config.Settings.AccessKeyId,
                AppServices.Config.GetSecret(), AppServices.Config.Settings.Region);
            var api = AppServices.CreateClient();
            await api.EnableRemoteDebugAsync(pk, dn);
            var session = new Services.NativeTunnelSession(
                AppServices.Log, rpc, pk, dn, svcType, svcType, svcIp, svcPort, 0);
            session.StatusChanged += m => L("[tunnel] " + m);
            await session.StartAsync();
            L($"[tunnel] local port: {session.LocalPort}");

            // 连本地端口发 HTTP 请求
            var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", session.LocalPort);
            var stream = tcp.GetStream();
            var req = Encoding.UTF8.GetBytes("GET / HTTP/1.0\r\nHost: 127.0.0.1\r\n\r\n");
            stream.Write(req, 0, req.Length);
            stream.Flush();
            var buf = new byte[65536];
            var deadline = DateTime.UtcNow.AddSeconds(25);
            var ms = new MemoryStream();
            while (DateTime.UtcNow < deadline && ms.Length == 0)
            {
                if (stream.DataAvailable)
                {
                    var n = stream.Read(buf, 0, buf.Length);
                    if (n > 0) ms.Write(buf, 0, n);
                }
                else { Thread.Sleep(300); }
            }
            var respText = Encoding.UTF8.GetString(ms.ToArray());
            L($"[tunnel] response bytes: {ms.Length}");
            var head = respText.Replace("\r", "").Replace("\n", " | ");
            if (head.Length > 400) head = head[..400];
            L("[tunnel] response head: " + head);
            tcp.Close();
            await session.StopAsync();
            Environment.ExitCode = ms.Length > 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            L("[tunnel-test] FAIL: " + ex.Message);
            Environment.ExitCode = 2;
        }
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
        Directory.CreateDirectory(dir);
        await File.WriteAllLinesAsync(Path.Combine(dir, "tunnel-test-result.txt"), lines);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppServices.Config.Save(); } catch { }
        // 清理运行中的项目隧道（不关闭运维通道，保留状态给下次）
        try
        {
            ViewModels.ProjectsViewModel.Instance?.ShutdownAsync()
                .ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch { }
        // 清理残留的隧道代理进程（仅限 BoxLink 释放目录下的）
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("iotx_ssh_agent"))
            {
                try
                {
                    var wmi = new System.Management.ManagementObject($"Win32_Process.Handle='{p.Id}'");
                    var cmd = wmi["CommandLine"]?.ToString() ?? "";
                    if (cmd.Contains("BoxLink")) p.Kill();
                }
                catch { }
            }
        }
        catch { }
        base.OnExit(e);
    }
}
