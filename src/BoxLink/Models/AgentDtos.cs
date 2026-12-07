namespace BoxLink.Models;

/// <summary>授权产品（QueryReceivedAuthProductList 信封中的 AuthProductInfo 项）。</summary>
public class ProductInfo
{
    public string ProductKey { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string Raw { get; set; } = "";
}

/// <summary>设备信息（信封 Data.SimpleDeviceInfo 项，字段名做大小写不敏感兼容）。</summary>
public class DeviceInfo
{
    public string ProductKey { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string NickName { get; set; } = "";
    public string Status { get; set; } = "";          // 数据通道：ONLINE / OFFLINE / UNACTIVE
    public string StatusRemoteDebug { get; set; } = ""; // 运维通道：online / offline
    public string ServiceMetaJson { get; set; } = "";   // 设备已配置的远程调试服务列表 JSON
    public string LastOnlineTime { get; set; } = "";
    public string NodeType { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string Raw { get; set; } = "";

    public bool IsOnline => string.Equals(Status, "ONLINE", StringComparison.OrdinalIgnoreCase);
    public bool IsRemoteDebugOn => string.Equals(StatusRemoteDebug, "online", StringComparison.OrdinalIgnoreCase);
}

/// <summary>设备分页结果。</summary>
public class DevicePageResult
{
    public List<DeviceInfo> Devices { get; set; } = new();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int PageCount { get; set; }
    public int Total { get; set; }
}

/// <summary>设备上配置的远程调试服务（GetRemoteDebugServiceMeta 返回项）。</summary>
public class DeviceServiceEntry
{
    public string ServiceName { get; set; } = "";
    public string ServiceType { get; set; } = "";
    public string ServiceIp { get; set; } = "";
    public int ServicePort { get; set; }

    public string Display => $"{ServiceName}  {ServiceType} {ServiceIp}:{ServicePort}";
}

/// <summary>隧道规格。</summary>
public class TunnelSpec
{
    public string AccessKey { get; set; } = "";
    public string AccessSecret { get; set; } = "";
    public string ProductKey { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string ServiceName { get; set; } = "SSH";
    public string ServiceType { get; set; } = "SSH";
    public string ServiceIp { get; set; } = "127.0.0.1";
    public int ServicePort { get; set; } = 22;
    public int LocalPort { get; set; } = 0;   // 0 = 自动分配
    public string Region { get; set; } = "cn-shanghai";
}

/// <summary>隧道状态机。</summary>
public enum TunnelState
{
    Starting,
    Active,
    Stopping,
    Stopped,
    Failed
}

/// <summary>代理 API 调用结果。</summary>
public class ApiCallResult
{
    public System.Text.Json.JsonDocument? Doc { get; set; }
    public string RawOutput { get; set; } = "";
    public string ErrorText { get; set; } = "";
    public bool Success { get; set; }
}
