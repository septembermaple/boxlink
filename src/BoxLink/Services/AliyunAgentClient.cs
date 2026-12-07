using System.Text.Json;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>
/// 阿里云 IoT OpenAPI 客户端（C# 原生 HTTPS 实现，经 AliyunRpcClient 签名调用）。
/// 响应结构均以真实凭据实测为准（见 tools\Test-Aliyun-Rpc.ps1）。
/// </summary>
public class AliyunAgentClient
{
    private readonly AliyunRpcClient _rpc;
    private readonly LogService _log;

    public AliyunAgentClient(LogService log, string accessKey, string accessSecret, string region)
    {
        _log = log;
        _rpc = new AliyunRpcClient(log, accessKey, accessSecret, region);
    }

    /// <summary>查询产品列表（主账号自己的产品；若为空则合并"被授权产品"以兼容 RAM 子账号场景）。</summary>
    public async Task<List<ProductInfo>> GetProductsAsync(CancellationToken ct = default)
    {
        var list = new List<ProductInfo>();

        // 1. 自己的产品（实测响应: Data.List.ProductInfo[], Data.Total/PageCount）
        var page = 1;
        while (true)
        {
            var root = await _rpc.CallAsync("QueryProductList", new Dictionary<string, string>
            {
                ["CurrentPage"] = page.ToString(),
                ["PageSize"] = "100",
            }, ct);

            int total = 0, pageCount = 1;
            if (root.TryGetProperty("Data", out var data))
            {
                if (data.TryGetProperty("Total", out var t) && t.TryGetInt32(out var tv)) total = tv;
                if (data.TryGetProperty("PageCount", out var pc) && pc.TryGetInt32(out var pv)) pageCount = pv;
                if (data.TryGetProperty("List", out var listObj) &&
                    listObj.TryGetProperty("ProductInfo", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        list.Add(new ProductInfo
                        {
                            ProductKey = GetStr(item, "ProductKey"),
                            ProductName = GetStr(item, "ProductName"),
                            Raw = item.GetRawText(),
                        });
                    }
                }
            }
            if (page >= pageCount || page >= 10) break;
            page++;
            _log.Info($"产品列表第 {page} 页（共 {total} 个产品）");
        }

        // 2. 兼容 RAM 子账号被授权场景：自己的产品为空时查被授权列表（实测: Data.AuthProductInfo[]）
        if (list.Count == 0)
        {
            try
            {
                var root = await _rpc.CallAsync("QueryReceivedAuthProductList", ct: ct);
                if (root.TryGetProperty("Data", out var data) &&
                    data.TryGetProperty("AuthProductInfo", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        list.Add(new ProductInfo
                        {
                            ProductKey = GetStr(item, "ProductKey"),
                            ProductName = GetStr(item, "ProductName"),
                            Raw = item.GetRawText(),
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"QueryReceivedAuthProductList 失败（忽略）: {FirstLine(ex.Message)}");
            }
        }

        _log.Info($"产品列表加载完成，共 {list.Count} 个");
        return list;
    }

    /// <summary>
    /// 分页查询设备。productKey 为空时进行<b>跨产品全局搜索</b>（实测 QueryDevicePage 不带
    /// ProductKey 而带 DeviceName 时做服务端模糊匹配，与原软件搜索行为一致）。
    /// </summary>
    public async Task<DevicePageResult> GetDevicesAsync(string? productKey, int page, int pageSize,
        string? deviceName = null, CancellationToken ct = default)
    {
        var biz = new Dictionary<string, string>
        {
            ["CurrentPage"] = page.ToString(),
            ["PageSize"] = pageSize.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(deviceName)) biz["DeviceName"] = deviceName;
        if (!string.IsNullOrWhiteSpace(productKey)) biz["ProductKey"] = productKey;

        var root = await _rpc.CallAsync("QueryDevicePage", biz, ct);

        var result = new DevicePageResult
        {
            Page = GetInt(root, "Page"),
            PageSize = GetInt(root, "PageSize"),
            PageCount = GetInt(root, "PageCount"),
            Total = GetInt(root, "Total"),
        };

        if (root.TryGetProperty("Data", out var data) &&
            data.TryGetProperty("SimpleDeviceInfo", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                result.Devices.Add(new DeviceInfo
                {
                    ProductKey = GetStr(item, "ProductKey"),
                    DeviceName = GetStr(item, "DeviceName"),
                    NickName = GetStr(item, "NickName", "IotId"),
                    Status = GetStr(item, "Status"),
                    StatusRemoteDebug = GetStr(item, "StatusRemoteDebug"),
                    ServiceMetaJson = GetStr(item, "ServiceMeta"),
                    LastOnlineTime = GetStr(item, "LastOnlineTime", "GmtOnline"),
                    NodeType = GetStr(item, "NodeType"),
                    ProductName = GetStr(item, "ProductName"),
                    Raw = item.GetRawText(),
                });
            }
        }
        _log.Info($"设备查询完成: {result.Devices.Count}/{result.Total} 台");

        // 逐台补充运维通道状态（原软件同款逻辑：QueryDeviceDebugStatus → Data="online"/"offline"）
        var gate = new SemaphoreSlim(4, 4);
        var tasks = result.Devices.Select(async d =>
        {
            try
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                var root = await _rpc.CallAsync("QueryDeviceDebugStatus", new Dictionary<string, string>
                {
                    ["ProductKey"] = d.ProductKey,
                    ["DeviceName"] = d.DeviceName,
                }, ct).ConfigureAwait(false);
                if (root.TryGetProperty("Data", out var dv) && dv.ValueKind == JsonValueKind.String)
                    d.StatusRemoteDebug = dv.GetString() ?? "";
            }
            catch { d.StatusRemoteDebug = "unknown"; }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        return result;
    }

    /// <summary>开启设备远程调试（建隧道前调用，与原软件行为一致）。</summary>
    public async Task<bool> EnableRemoteDebugAsync(string productKey, string deviceName, CancellationToken ct = default)
    {
        try
        {
            await _rpc.CallAsync("EnableDeviceRemoteDebug", new Dictionary<string, string>
            {
                ["ProductKey"] = productKey,
                ["DeviceName"] = deviceName,
            }, ct);
            _log.Info($"EnableDeviceRemoteDebug({deviceName}): 成功");
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"EnableDeviceRemoteDebug({deviceName}): {FirstLine(ex.Message)}");
            return false;
        }
    }

    /// <summary>关闭设备远程调试（停止隧道时 best-effort 调用）。</summary>
    public async Task<bool> DisableRemoteDebugAsync(string productKey, string deviceName, CancellationToken ct = default)
    {
        try
        {
            await _rpc.CallAsync("DisableDeviceRemoteDebug", new Dictionary<string, string>
            {
                ["ProductKey"] = productKey,
                ["DeviceName"] = deviceName,
            }, ct);
            _log.Info($"DisableDeviceRemoteDebug({deviceName}): 成功");
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"DisableDeviceRemoteDebug({deviceName}): {FirstLine(ex.Message)}");
            return false;
        }
    }

    /// <summary>
    /// 查询设备上配置的远程调试服务列表（实测响应: Data 为 JSON 字符串数组，
    /// 项含 service_ip/service_name/service_port/service_type）。
    /// </summary>
    public async Task<List<DeviceServiceEntry>> GetServiceMetaAsync(string productKey, string deviceName,
        CancellationToken ct = default)
    {
        var root = await _rpc.CallAsync("GetRemoteDebugServiceMeta", new Dictionary<string, string>
        {
            ["ProductKey"] = productKey,
            ["DeviceName"] = deviceName,
        }, ct);

        var list = new List<DeviceServiceEntry>();
        if (root.TryGetProperty("Data", out var data) && data.ValueKind == JsonValueKind.String)
        {
            try
            {
                var arr = JsonDocument.Parse(data.GetString() ?? "[]").RootElement;
                if (arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        list.Add(new DeviceServiceEntry
                        {
                            ServiceIp = GetStr(item, "service_ip"),
                            ServiceName = GetStr(item, "service_name"),
                            ServiceType = GetStr(item, "service_type"),
                            ServicePort = item.TryGetProperty("service_port", out var sp) &&
                                          sp.TryGetInt32(out var spv) ? spv : 0,
                        });
                    }
                }
            }
            catch (JsonException ex)
            {
                _log.Warn($"服务列表解析失败: {ex.Message}");
            }
        }
        return list;
    }

    /// <summary>测试连接：拉一次产品列表。</summary>
    public async Task<int> TestConnectionAsync(CancellationToken ct = default)
    {
        var products = await GetProductsAsync(ct);
        _log.Info($"测试连接成功，产品数: {products.Count}");
        return products.Count;
    }

    private static string GetStr(JsonElement e, params string[] keys)
    {
        foreach (var k in keys)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString() ?? "";
                if (string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind == JsonValueKind.Number)
                    return p.Value.GetRawText();
            }
        }
        return "";
    }

    private static int GetInt(JsonElement e, string key)
    {
        foreach (var p in e.EnumerateObject())
        {
            if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) &&
                p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var v))
                return v;
        }
        return 0;
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
