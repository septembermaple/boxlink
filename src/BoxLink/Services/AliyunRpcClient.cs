using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace BoxLink.Services;

/// <summary>
/// 阿里云 Pop RPC V1 签名客户端（C# 原生实现，HTTPS 443）。
/// 本机实测结论：Go 代理内置的 HTTP 调用会被部分终端安全环境（零信任/代理 TUN）拦截，
/// 而原生 HTTPS 稳定可用，且 .NET HttpClient 自动跟随系统代理。
/// 签名算法已用真实凭据在 PowerShell 中验证通过。
/// </summary>
public class AliyunRpcClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly LogService _log;
    private readonly string _accessKey;
    private readonly string _accessSecret;
    private readonly string _region;

    public AliyunRpcClient(LogService log, string accessKey, string accessSecret, string region)
    {
        _log = log;
        _accessKey = accessKey;
        _accessSecret = accessSecret;
        _region = string.IsNullOrWhiteSpace(region) ? "cn-shanghai" : region;
    }

    private string Endpoint =>
        string.Equals(_region, "central", StringComparison.OrdinalIgnoreCase)
            ? "iot.aliyuncs.com"   // 中央端点：StartDeviceDebug 等内部 API 只在这里存在
            : $"iot.{_region}.aliyuncs.com";

    /// <summary>RFC3986 百分号编码（阿里云 Pop 规则）。</summary>
    private static string PercentEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                c == '-' || c == '.' || c == '_' || c == '~')
            {
                sb.Append(c);
            }
            else if (c == ' ') { sb.Append("%20"); }
            else if (c == '*') { sb.Append("%2A"); }
            else { sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture)); }
        }
        return sb.ToString();
    }

    /// <summary>构造带签名的请求 URL。</summary>
    private string BuildUrl(string action, Dictionary<string, string> bizParams)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["AccessKeyId"] = _accessKey,
            ["Action"] = action,
            ["Format"] = "JSON",
            ["RegionId"] = _region,
            ["SignatureMethod"] = "HMAC-SHA1",
            ["SignatureNonce"] = Guid.NewGuid().ToString("N"),
            ["SignatureVersion"] = "1.0",
            ["Timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["Version"] = "2018-01-20",
        };
        foreach (var kv in bizParams) all[kv.Key] = kv.Value;

        var canon = string.Join("&", all.Select(kv => $"{PercentEncode(kv.Key)}={PercentEncode(kv.Value)}"));
        var stringToSign = "GET&" + PercentEncode("/") + "&" + PercentEncode(canon);

        using var hmac = new System.Security.Cryptography.HMACSHA1(Encoding.UTF8.GetBytes(_accessSecret + "&"));
        var sig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));

        return $"https://{Endpoint}/?{canon}&Signature={Uri.EscapeDataString(sig)}";
    }

    /// <summary>调用 API 并返回 JSON 根元素（网关对业务错误也返回非 200 状态码 + JSON 体，统一读体解析）。</summary>
    public async Task<JsonElement> CallAsync(string action, Dictionary<string, string>? bizParams = null,
        CancellationToken ct = default)
    {
        var url = BuildUrl(action, bizParams ?? new Dictionary<string, string>());
        _log.Info($"RPC 调用: {action}");

        using var resp = await Http.GetAsync(url, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        JsonElement root;
        try
        {
            root = JsonDocument.Parse(body).RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new AgentApiException($"{action}: 网关返回非 JSON 响应 (HTTP {(int)resp.StatusCode}) {Trunc(body)}");
        }

        // 业务错误：Success=false 或存在错误结构（IoT 风格错误用 ErrorMessage，网关风格用 Message）
        bool success = !root.TryGetProperty("Success", out var succ) || succ.ValueKind != JsonValueKind.False;
        if (!success)
        {
            var code = root.TryGetProperty("Code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() : (root.TryGetProperty("Code", out var c2) ? c2.GetRawText() : "");
            var msg = root.TryGetProperty("ErrorMessage", out var em) && em.ValueKind == JsonValueKind.String
                ? em.GetString() : (root.TryGetProperty("Message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() : root.GetRawText());
            throw new AgentApiException($"{action} 失败: Code={code}, Message={msg}");
        }
        return root;
    }

    private static string Trunc(string s) => s.Length <= 200 ? s : s[..200] + "…";
}

/// <summary>阿里云 API 调用失败。</summary>
public class AgentApiException : Exception
{
    public AgentApiException(string message) : base(message) { }
}
