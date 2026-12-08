using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace BoxLink.Services;

/// <summary>
/// C# 原生隧道会话：不走 Go 代理，直接实现"取 token → WSS → JSON 握手 → 数据中继"协议。
/// 背景：部分终端环境拦截 Go 代理的 HTTP 调用导致其内部 fetch token 卡死（101003），
/// 而 C# HTTPS/WSS 在相同环境下稳定。协议依据对代理二进制的逆向 + 实测抓取（docs/AGENT_CONTRACT.md）。
/// </summary>
public class NativeTunnelSession
{
    private static readonly string WssHost = "frontend-iotx-remote-debug.aliyun.com";
    private static readonly string[] WssPaths = { "/", "/websocket", "/ws", "/debug" };

    private readonly LogService _log;
    private readonly AliyunRpcClient _rpc;
    private DateTime _startAt = DateTime.UtcNow;

    public string ProductKey { get; }
    public string DeviceName { get; }
    public string ServiceName { get; }
    public string ServiceType { get; }
    public string ServiceIp { get; }
    public int ServicePort { get; }
    public int LocalPort { get; private set; }

    public event Action<string>? StatusChanged;

    /// <summary>帧级诊断日志开关（--ssh-test 等排查场景用）。</summary>
    public bool FrameLog { get; set; }

    /// <summary>帧日志标签（区分并发会话）。</summary>
    public string LogTag { get; set; } = "";

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile bool _stopping;

    public NativeTunnelSession(LogService log, AliyunRpcClient rpc,
        string productKey, string deviceName, string serviceName, string serviceType,
        string serviceIp, int servicePort, int localPort)
    {
        _log = log;
        _rpc = rpc;
        ProductKey = productKey;
        DeviceName = deviceName;
        ServiceName = serviceName;
        ServiceType = serviceType;
        ServiceIp = serviceIp;
        ServicePort = servicePort;
        LocalPort = localPort;
    }

    private void SetStatus(string msg)
    {
        _log.Info($"[native {DeviceName}/{ServiceName}] {msg}");
        StatusChanged?.Invoke(msg);
    }

    /// <summary>启动本地监听；每个本地连接独立完成一次"WSS+握手+中继"。</summary>
    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        if (LocalPort <= 0)
        {
            var tmp = new TcpListener(IPAddress.Loopback, 0);
            tmp.Start();
            LocalPort = ((IPEndPoint)tmp.LocalEndpoint).Port;
            tmp.Stop();
        }
        _listener = new TcpListener(IPAddress.Loopback, LocalPort);
        _listener.Start();
        SetStatus($"本地监听 127.0.0.1:{LocalPort}（原生隧道）");
        _ = AcceptLoopAsync(_cts.Token).ConfigureAwait(false);
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _stopping = true;
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        SetStatus("已停止");
        await Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_stopping)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                // 监听异常绝不能让隧道监听静默死亡——否则本地端口全部拒绝连接、
                // 新会话无法建立（传输中的连接不受影响，表现为"能用但新连接被拒"）。
                // 重建监听继续接受。
                SetStatus($"本地监听异常（{FirstLine(ex.Message)}），重建监听");
                try { _listener?.Stop(); } catch { }
                while (!ct.IsCancellationRequested && !_stopping)
                {
                    try
                    {
                        _listener = new TcpListener(IPAddress.Loopback, LocalPort);
                        _listener.Start();
                        SetStatus($"本地监听已重建: 127.0.0.1:{LocalPort}");
                        break;
                    }
                    catch (Exception ex2)
                    {
                        SetStatus($"重建监听失败（{FirstLine(ex2.Message)}），2s 后重试");
                        try { await Task.Delay(2000, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                    }
                }
                continue;
            }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient local, CancellationToken ct)
    {
        try
        {
            _startAt = DateTime.UtcNow;
            SetStatus("本地连接接入，开始建云上隧道…");

            // 1. 取一次性 tenant_token（C# 原生 HTTPS；参数名为标准 PascalCase）
            var tokenResp = await _rpc.CallAsync("GetRemoteDebugToken", new Dictionary<string, string>
            {
                ["ProductKey"] = ProductKey,
                ["DeviceName"] = DeviceName,
            }, ct).ConfigureAwait(false);
            string tenantToken = tokenResp.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(tenantToken))
                throw new InvalidOperationException("GetRemoteDebugToken 未返回 tenant_token");

            // 2. WSS 连接（多路径尝试）
            WebSocket ws = null!;
            string usedPath = "";
            foreach (var path in WssPaths)
            {
                try
                {
                    var ws2 = new ClientWebSocket();
                    // 禁用 WebSocket 协议层 ping：实测云端代理对 ping 处理异常（约 20~30s 时点断开会话），
                    // 长连接保活由 SSH 层 keepalive（业务数据帧）承担
                    ws2.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan;
                    var uri = new Uri($"wss://{WssHost}{path}");
                    using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    link.CancelAfter(TimeSpan.FromSeconds(10));
                    await ws2.ConnectAsync(uri, link.Token).ConfigureAwait(false);
                    ws = ws2; usedPath = path;
                    SetStatus($"WSS 已连接: {WssHost}{path}");
                    break;
                }
                catch (Exception ex)
                {
                    _log.Info($"[native] path {path} 失败: {FirstLine(ex.Message)}");
                }
            }
            if (ws is null || ws.State != WebSocketState.Open)
                throw new InvalidOperationException("WSS 连接失败（所有候选路径）");

            // 3. JSON 握手（msg_type=2）
            var clientId = Guid.NewGuid().ToString("N");
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["tenant_token"] = tenantToken,
                ["uuid"] = clientId,
                ["product_key"] = ProductKey,
                ["device_name"] = DeviceName,
                ["service_port"] = ServicePort,
                ["service_ip"] = ServiceIp,
                ["service_name"] = ServiceName,
                ["service_type"] = ServiceType,
            });
            var envelope = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["msg_type"] = 2,
                ["service_type"] = 0,
                ["payload_len"] = Encoding.UTF8.GetByteCount(payload),
                ["msg_id"] = Guid.NewGuid().ToString(),
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["token"] = "connect_token",
            });
            var handshake = envelope + "\r\n\r\n" + payload;
            await ws.SendAsync(Encoding.UTF8.GetBytes(handshake), WebSocketMessageType.Text, true, ct)
                .ConfigureAwait(false);
            SetStatus("握手帧已发送");

            // 4. 读握手响应（TEXT）：envelope \r\n\r\n payload
            var resp = await ReadMessageAsync(ws, ct).ConfigureAwait(false);
            if (resp is null)
                throw new InvalidOperationException("握手无响应");
            var respText = Encoding.UTF8.GetString(resp.Value.bytes);
            SetStatus($"握手响应: {Trunc(respText, 300)}");

            // 校验 auth
            if (respText.Contains("101003") || respText.Contains("auth error"))
                throw new InvalidOperationException("云端鉴权失败(tenant token auth error)：token 可能已过期或设备未授权");

            // 解析握手响应信封：云端会下发会话令牌（后续数据帧 token 用它）
            string sessionToken = "connect_token";
            try
            {
                var envPart = respText.Split("\r\n\r\n")[0];
                var doc = JsonDocument.Parse(envPart).RootElement;
                if (doc.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String)
                    sessionToken = tk.GetString() ?? sessionToken;
            }
            catch { }
            SetStatus($"握手成功，会话令牌: {sessionToken}");

            // 5. 数据中继（内含会话活性看门狗）
            await RelayAsync(local, ws, sessionToken, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetStatus("隧道错误: " + FirstLine(ex.Message));
        }
        finally
        {
            try { local.Close(); } catch { }
        }
    }

    private async Task RelayAsync(TcpClient local, WebSocket ws, string sessionToken, CancellationToken ct)
    {
        var net = local.GetStream();
        var buf = new byte[8192];

        // 下行空闲判定阈值（秒）：云端静默删会话的兜底自愈窗口。
        // ServerAlive 保活间隔 10s（正常空闲峰值约 10s），取 60s = 连续 6 个保活周期无下行才判定
        const int WatchdogIdleSeconds = 60;

        // 会话活性看门狗（每连接独立的下行时间戳）：
        // 云端会静默丢弃空闲会话（无 RELEASE/无 WSS Close，TCP 半开），中继僵死而无任何日志。
        // 下行空闲超阈值 → 主动断开本地 SSH 连接 → ssh.exe 感知退出 → ProjectTunnelRunner 自动重连自愈。
        var lastDownlink = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    await Task.Delay(5000, ct).ConfigureAwait(false);
                    var idle = (DateTime.UtcNow - lastDownlink).TotalSeconds;
                    if (idle > WatchdogIdleSeconds)
                    {
                        SetStatus($"会话下行空闲 {idle:F0}s——云端已静默丢弃该会话，断开本地连接触发自动重连");
                        try { local.Close(); } catch { }
                        break;
                    }
                }
            }
            catch { }
        }, ct);

        var recvTask = Task.Run(async () =>
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var msg = await ReadMessageAsync(ws, ct);
                if (msg is null)
                {
                    // 返回 null 有两种情况：WSS 真正关闭 / 15s 读取超时。
                    // ServerAlive 保活流量间隔可达 30s——超时但 WSS 仍存活时必须继续等待收帧；
                    // 若在此退出循环，下方 local.Close() 会杀死健康的 SSH 传输连接（30s 断连元凶）
                    if (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                        continue;
                    if (FrameLog) _log.Info($"[frame{LogTag}] ↓ 会话关闭/读取结束");
                    if (!ct.IsCancellationRequested)
                        SetStatus($"云端 WebSocket 连接已关闭（{ws.State}）——断开本地 SSH 传输连接");
                    break;
                }
                var (bytes, type) = msg.Value;
                if (FrameLog) _log.Info($"[frame{LogTag}] ↓ {bytes.Length}B {type} (t+{(DateTime.UtcNow - _startAt).TotalSeconds:F0}s)");
                lastDownlink = DateTime.UtcNow;

                // 统一按信封 msg_type 分派（上游 net_protocol.h）：
                //   21=设备下行数据（写入 SSH 流）  0=RESP_OK  4=NEW_SESSION  5=RELEASE_SESSION（云端释放会话）
                //   其它控制帧一律不写 SSH 流 —— 误写会破坏 SSH 协议（Bad packet length → 连接崩溃）
                var (msgType, payload) = ParseDownstreamFrames(bytes);
                if (msgType == 21 && payload.Length > 0)
                {
                    await net.WriteAsync(payload, 0, payload.Length, ct).ConfigureAwait(false);
                    await net.FlushAsync(ct).ConfigureAwait(false);
                    continue;
                }
                if (msgType == 5)
                {
                    SetStatus("云端释放会话（调试通道关闭）——本地连接关闭");
                    break; // 优雅结束中继，local 在外层 finally 关闭
                }
                if (msgType != 21)
                {
                    if (type == WebSocketMessageType.Text && payload.Length == 0)
                        SetStatus($"云端TEXT帧: {Trunc(Encoding.UTF8.GetString(bytes), 200)}");
                    else if (FrameLog)
                        _log.Info($"[frame{LogTag}] ↓ 忽略控制帧 msg_type={msgType}");
                    continue;
                }
            }

            // WSS 已真正结束（关闭/中止/释放）：立即关闭本地连接，解除中继读阻塞。
            //（ssh.exe 僵死时其套接字不会主动关闭，中继会一直卡在 net.ReadAsync 上，
            //  表现为"运行中但零日志、访问无响应"——关闭本地连接让中继立即收尾）
            try { local.Close(); } catch { }
        }, ct);

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                int n = await net.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                var chunk = new byte[n];
                Array.Copy(buf, chunk, n);
                await SendDataFrameAsync(ws, sessionToken, chunk, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }   // 看门狗/recvTask 关闭本地连接会中断挂起的读

        try { local.Close(); } catch { }
        // 主动释放会话（msg_type=5 RELEASE_SESSION）：告知云端/设备端立即释放 SSH 中继槽位。
        // 若不发此帧，设备侧 agent 需数分钟超时才发现会话已死——期间所有新会话握手成功后
        // 会被云端立即关闭（日志实证：握手成功后 0~2s 即 Closed，连续多次被拒）。
        // 原软件代理断开时会发送此帧——这是"原软件不断线、新连接秒通"的必要环节。
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                using var rel = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
                rel.CancelAfter(2000);
                var envelope = string.Format(
                    "{{\"msg_type\": 5,\"payload_len\": 0,\"msg_id\": \"{0}\",\"timestamp\":{1},\"token\":\"{2}\"}}\r\n\r\n",
                    Guid.NewGuid().ToString(),
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sessionToken);
                await ws.SendAsync(Encoding.UTF8.GetBytes(envelope), WebSocketMessageType.Text, true, rel.Token)
                    .ConfigureAwait(false);
                _log.Info($"[native {DeviceName}/{ServiceName}] 已发送会话释放帧（RELEASE_SESSION）");
            }
        }
        catch { /* 会话即将关闭，释放失败无影响 */ }
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
        try { await recvTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    }

    /// <summary>
    /// 发送数据帧（协议定义来自上游 net_protocol.h）：
    /// BINARY 帧 = MSG_HEAD_FMT 信封 {"msg_type":22(CONSUMER_RAW),"payload_len":N,"msg_id","timestamp","token"}\r\n\r\n + 原始字节。
    /// </summary>
    private async Task SendDataFrameAsync(WebSocket ws, string sessionToken, byte[] payload, CancellationToken ct)
    {
        var envelope = string.Format(
            "{{\"msg_type\": {0},\"payload_len\": {1},\"msg_id\": \"{2}\",\"timestamp\":{3},\"token\":\"{4}\"}}\r\n\r\n",
            22, payload.Length, Guid.NewGuid().ToString(),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sessionToken);
        var envBytes = Encoding.UTF8.GetBytes(envelope);
        var frame = new byte[envBytes.Length + payload.Length];
        Array.Copy(envBytes, frame, envBytes.Length);
        Array.Copy(payload, 0, frame, envBytes.Length, payload.Length);
        if (FrameLog) _log.Info($"[frame{LogTag}] ↑ {payload.Length}B (t+{(DateTime.UtcNow - _startAt).TotalSeconds:F0}s)");
        await ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 从云端 BINARY 帧提取净载荷。候选格式：
    /// a) 整帧即净载荷；b) [4B LE 长度][载荷]；c) [envelope JSON][载荷]（payload_len 切分）。
    /// 优先记录原始 hex 便于联调修正。
    /// </summary>
    private byte[] ExtractBinaryPayload(byte[] frame)
    {
        if (frame.Length == 0) return frame;
        // 先记录前 64 字节供联调
        var hex = string.Join(" ", frame.Take(64).Select(b => b.ToString("X2")));
        _log.Info($"[native] 云端BINARY帧 {frame.Length}B: {hex}");

        // 候选 c: 找到第一个 '{'，解析 envelope JSON（含 payload_len），其后即载荷
        if (frame[0] == (byte)'{')
        {
            try
            {
                var text = Encoding.UTF8.GetString(frame);
                var idx = text.IndexOf("}", StringComparison.Ordinal);
                // envelope 以第一个完整 JSON 对象结束（简单实现：找 "}"+非数字）——
                // 更稳妥：遍历大括号配对
                int depth = 0, end = -1;
                for (int i = 0; i < frame.Length; i++)
                {
                    var ch = (char)frame[i];
                    if (ch == '{') depth++;
                    else if (ch == '}')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
                if (end >= 0)
                {
                    var envText = Encoding.UTF8.GetString(frame, 0, end + 1);
                    var doc = JsonDocument.Parse(envText).RootElement;
                    int plen = doc.TryGetProperty("payload_len", out var pl) && pl.TryGetInt32(out var pv) ? pv : -1;
                    // 同 ParseDownstreamFrames：分隔符固定精确匹配 \r\n\r\n，避免误吞 payload 开头的 \r\n
                    int payloadStart = end + 1;
                    if (payloadStart + 4 <= frame.Length &&
                        frame[payloadStart] == (byte)'\r' && frame[payloadStart + 1] == (byte)'\n' &&
                        frame[payloadStart + 2] == (byte)'\r' && frame[payloadStart + 3] == (byte)'\n')
                    {
                        payloadStart += 4;
                    }
                    int rest = frame.Length - payloadStart;
                    if (plen > 0 && rest >= plen) return frame[payloadStart..(payloadStart + plen)];
                    return frame[payloadStart..];
                }
            }
            catch (Exception ex)
            {
                _log.Info($"[native] envelope 解析失败: {FirstLine(ex.Message)}，整帧作为载荷");
            }
        }
        return frame;
    }

    /// <summary>
    /// 解析下行帧：帧首为 '{' 时按信封 JSON（大括号配对）取 msg_type 与载荷。
    /// 大流量时云端会把多个 SSH 数据包合并在一条 WSS 消息里（envelope+payload 反复拼接），
    /// 因此按 payload_len 循环切分，所有 msg_type=21 的载荷按序合并返回；
    /// 控制帧（5/0 等）跳过不进数据流。裸数据帧（无信封）按数据兜底。
    /// </summary>
    private (int MsgType, byte[] Payload) ParseDownstreamFrames(byte[] frame)
    {
        if (frame.Length == 0) return (0, Array.Empty<byte>());
        var parts = new List<byte[]>();
        int ctrlType = -1;
        int offset = 0;
        while (offset < frame.Length)
        {
            if (frame[offset] != (byte)'{')
            {
                parts.Add(frame[offset..]);   // 裸数据（无信封）
                break;
            }
            int depth = 0, end = -1;
            for (int i = offset; i < frame.Length; i++)
            {
                var ch = (char)frame[i];
                if (ch == '{') depth++;
                else if (ch == '}') { depth--; if (depth == 0) { end = i; break; } }
            }
            if (end < 0) { parts.Add(frame[offset..]); break; }
            try
            {
                var envText = Encoding.UTF8.GetString(frame, offset, end + 1 - offset);
                var doc = JsonDocument.Parse(envText).RootElement;
                int msgType = doc.TryGetProperty("msg_type", out var mt) && mt.TryGetInt32(out var mv) ? mv : -1;
                int plen = doc.TryGetProperty("payload_len", out var pl) && pl.TryGetInt32(out var pv) ? pv : -1;
                // 信封后是固定分隔符 "\r\n\r\n"：必须精确匹配才跳过。
                // 不能用 while 吞所有 \r\n —— payload（SSH 密文）开头恰好是 \r\n 时（概率约 1/128）
                // 会被误吞导致 SSH 流缺字节（Bad packet length → 会话崩溃）
                int start = end + 1;
                if (start + 4 <= frame.Length &&
                    frame[start] == (byte)'\r' && frame[start + 1] == (byte)'\n' &&
                    frame[start + 2] == (byte)'\r' && frame[start + 3] == (byte)'\n')
                {
                    start += 4;
                }
                else if (FrameLog)
                {
                    _log.Info($"[frame{LogTag}] 信封后分隔符 \\r\\n\\r\\n 不匹配（offset={start}），payload 从原位开始");
                }
                int avail = frame.Length - start;
                int take = plen > 0 && avail >= plen ? plen : avail;
                if (msgType == 21) parts.Add(frame[start..(start + take)]);
                else if (ctrlType < 0) ctrlType = msgType;
                offset = start + take;
            }
            catch
            {
                parts.Add(frame[offset..]);   // 信封解析失败：剩余按数据兜底
                break;
            }
        }
        if (parts.Count == 0) return (ctrlType < 0 ? 0 : ctrlType, Array.Empty<byte>());
        var total = parts.Sum(p => p.Length);
        var merged = new byte[total];
        int w = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, merged, w, p.Length); w += p.Length; }
        return (21, merged);
    }

    private static async Task<(byte[] bytes, WebSocketMessageType type)?> ReadMessageAsync(
        WebSocket ws, CancellationToken ct)
    {
        var ms = new MemoryStream();
        var buf = new byte[16384];
        var deadline = TimeSpan.FromSeconds(15);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
        link.CancelAfter(deadline);
        try
        {
            while (true)
            {
                var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), link.Token);
                if (res.MessageType == WebSocketMessageType.Close) return null;
                if (res.Count > 0) ms.Write(buf, 0, res.Count);
                if (res.EndOfMessage)
                    return (ms.ToArray(), res.MessageType);
            }
        }
        catch (OperationCanceledException) { return null; }
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";
    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
