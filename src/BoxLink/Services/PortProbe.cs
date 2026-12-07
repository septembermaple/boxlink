using System.Diagnostics;
using System.Net.Sockets;

namespace BoxLink.Services;

/// <summary>本地映射端口快速探测：设备侧服务是否响应（避免打开空白页面误导用户）。</summary>
public static class PortProbe
{
    /// <summary>
    /// 向 127.0.0.1:{port} 发一个 HTTP GET，timeoutMs 内收到任意字节视为"设备侧有响应"。
    /// true = 服务就绪（任何 HTTP 响应，含 302/404）；false = 空响应/连接关闭（设备侧服务未就绪）。
    /// </summary>
    public static async Task<bool> HasResponseAsync(int port, int timeoutMs = 3000)
    {
        try
        {
            using var tcp = new TcpClient();
            var connectTask = tcp.ConnectAsync("127.0.0.1", port);
            var finished = await Task.WhenAny(connectTask, Task.Delay(timeoutMs));
            if (finished != connectTask || !tcp.Connected) return false;

            using var stream = tcp.GetStream();
            stream.ReadTimeout = timeoutMs;
            var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: 127.0.0.1\r\n\r\n");
            await stream.WriteAsync(req, 0, req.Length);
            await stream.FlushAsync();

            var buf = new byte[256];
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (stream is NetworkStream ns && !ns.DataAvailable)
                {
                    await Task.Delay(150);
                    continue;
                }
                var n = await stream.ReadAsync(buf, 0, buf.Length);
                if (n > 0) return true; // 任何字节都算响应（HTTP 头 / TLS / 302）
                return false;           // 连接被关闭且 0 字节 = 设备侧无响应
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
