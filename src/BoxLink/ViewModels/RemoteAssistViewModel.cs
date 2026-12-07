using System.Collections.ObjectModel;
using System.Windows;
using BoxLink.Models;
using BoxLink.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BoxLink.ViewModels;

/// <summary>透传页签总编排：全局设备搜索（与原软件一致）+ 原生隧道管理。凭据统一使用全局设置。</summary>
public partial class RemoteAssistViewModel : ObservableObject
{
    [ObservableProperty] private string _statusBar = "就绪";
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<ProductInfo> Products { get; } = new();
    [ObservableProperty] private ProductInfo? _selectedProduct;

    /// <summary>设备名称关键字（跨产品全局搜索，与原软件"设备名称"框一致）。</summary>
    [ObservableProperty] private string _searchKeyword = "";

    public ObservableCollection<DeviceInfo> Devices { get; } = new();
    [ObservableProperty] private DeviceInfo? _selectedDevice;

    [ObservableProperty] private int _curPage = 1;
    [ObservableProperty] private int _pageCount = 1;
    [ObservableProperty] private int _total;
    [ObservableProperty] private string _pageInfo = "未加载";

    // 新建隧道面板
    [ObservableProperty] private string _tunnelDeviceName = "";
    [ObservableProperty] private string _tunnelProductKey = "";
    [ObservableProperty] private string _serviceType = "HTTP";
    [ObservableProperty] private string _serviceIp = "127.0.0.1";
    [ObservableProperty] private string _servicePort = "80";
    [ObservableProperty] private string _localPort = "";   // 留空 = 自动分配
    [ObservableProperty] private bool _tunnelPanelOpen;

    /// <summary>设备上配置的服务列表（GetRemoteDebugServiceMeta），用于预填透传参数。</summary>
    public ObservableCollection<string> DeviceServices { get; } = new();
    [ObservableProperty] private string? _selectedService;

    public ObservableCollection<TunnelItemViewModel> Tunnels { get; } = new();

    public RemoteAssistViewModel()
    {
    }

    /// <summary>按全局设置凭据构建客户端。</summary>
    private AliyunAgentClient BuildClient() => AppServices.CreateClient();

    [RelayCommand]
    private async Task LoadProductsAsync()
    {
        IsBusy = true;
        try
        {
            var products = await BuildClient().GetProductsAsync();
            Products.Clear();
            foreach (var p in products) Products.Add(p);
            StatusBar = $"已加载 {products.Count} 个产品";
            if (Products.Count > 0) SelectedProduct = Products[0];
        }
        catch (Exception ex)
        {
            StatusBar = "产品列表加载失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task QueryDevicesAsync() => await LoadDevicesAsync(1);

    [RelayCommand]
    private async Task PrevPageAsync() { if (CurPage > 1) await LoadDevicesAsync(CurPage - 1); }

    [RelayCommand]
    private async Task NextPageAsync() { if (CurPage < PageCount) await LoadDevicesAsync(CurPage + 1); }

    private async Task LoadDevicesAsync(int page)
    {
        var client = BuildClient();
        IsBusy = true;
        try
        {
            DevicePageResult r;
            if (!string.IsNullOrWhiteSpace(SearchKeyword))
            {
                // 全局搜索：跨产品按设备名模糊匹配（与原软件一致）
                r = await client.GetDevicesAsync(null, page, 20, SearchKeyword.Trim());
            }
            else if (SelectedProduct is not null)
            {
                r = await client.GetDevicesAsync(SelectedProduct.ProductKey, page,
                    AppServices.Config.Settings.PageSize);
            }
            else
            {
                StatusBar = "请输入设备名称关键字搜索，或先选择产品";
                return;
            }
            Devices.Clear();
            foreach (var d in r.Devices) Devices.Add(d);
            CurPage = Math.Max(1, r.Page);
            PageCount = Math.Max(1, r.PageCount);
            Total = r.Total;
            PageInfo = $"第 {CurPage}/{PageCount} 页，共 {Total} 台";
            StatusBar = $"查询完成（{Total} 台）";
        }
        catch (Exception ex)
        {
            StatusBar = "设备查询失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedDeviceChanged(DeviceInfo? value)
    {
        if (value is null) return;
        // 预填隧道面板并展开；服务列表按需拉取（搜索响应一般不带 ServiceMeta）
        TunnelDeviceName = value.DeviceName;
        TunnelProductKey = value.ProductKey;
        TunnelPanelOpen = true;
        if (!string.IsNullOrWhiteSpace(value.ServiceMetaJson))
            LoadDeviceServicesFromMeta(value);
        else
            _ = LoadDeviceServicesAsync(value);
        var s = AppServices.Config.Settings;
        if (s.LastSelectedDevice != value.DeviceName)
        {
            s.LastSelectedDevice = value.DeviceName;
            AppServices.Config.Save();
        }
    }

    /// <summary>按需拉取设备上配置的服务列表（GetRemoteDebugServiceMeta）。</summary>
    private async Task LoadDeviceServicesAsync(DeviceInfo device)
    {
        try
        {
            var services = await BuildClient().GetServiceMetaAsync(device.ProductKey, device.DeviceName);
            DeviceServices.Clear();
            foreach (var sv in services) DeviceServices.Add(sv.Display);
            if (DeviceServices.Count > 0) SelectedService = DeviceServices[0];
        }
        catch (Exception ex)
        {
            AppServices.Log.Warn($"服务列表加载失败: {FirstLine(ex.Message)}");
        }
    }

    /// <summary>解析设备响应内嵌的 ServiceMeta JSON，填充服务下拉。</summary>
    private void LoadDeviceServicesFromMeta(DeviceInfo device)
    {
        DeviceServices.Clear();
        try
        {
            if (!string.IsNullOrWhiteSpace(device.ServiceMetaJson))
            {
                var arr = System.Text.Json.JsonDocument.Parse(device.ServiceMetaJson).RootElement;
                if (arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var ip = item.TryGetProperty("service_ip", out var a) ? a.GetString() : "";
                        var name = item.TryGetProperty("service_name", out var b) ? b.GetString() : "";
                        var type = item.TryGetProperty("service_type", out var c) ? c.GetString() : "";
                        var port = item.TryGetProperty("service_port", out var d) && d.TryGetInt32(out var pv) ? pv : 0;
                        DeviceServices.Add($"{name}  {type} {ip}:{port}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Log.Warn($"ServiceMeta 解析失败: {ex.Message}");
        }
        if (DeviceServices.Count > 0) SelectedService = DeviceServices[0];
    }

    /// <summary>开启运维通道（右键菜单）。</summary>
    [RelayCommand]
    private async Task EnableOpsChannelAsync(DeviceInfo? device)
    {
        if (device is null) return;
        IsBusy = true;
        StatusBar = $"正在开启 {device.DeviceName} 的运维通道…";
        try
        {
            await BuildClient().EnableRemoteDebugAsync(device.ProductKey, device.DeviceName);
            StatusBar = $"运维通道开启指令已下发（{device.DeviceName}），正在刷新状态…";
            await LoadDevicesAsync(CurPage);
        }
        catch (Exception ex)
        {
            StatusBar = "开启运维通道失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    /// <summary>关闭运维通道（右键菜单，设备离线时置灰不可用）。</summary>
    [RelayCommand]
    private async Task DisableOpsChannelAsync(DeviceInfo? device)
    {
        if (device is null) return;
        if (!device.IsOnline)
        {
            StatusBar = $"设备 {device.DeviceName} 数据通道离线，无法关闭运维通道";
            return;
        }
        IsBusy = true;
        StatusBar = $"正在关闭 {device.DeviceName} 的运维通道…";
        try
        {
            await BuildClient().DisableRemoteDebugAsync(device.ProductKey, device.DeviceName);
            StatusBar = $"运维通道关闭指令已下发（{device.DeviceName}），正在刷新状态…";
            await LoadDevicesAsync(CurPage);
        }
        catch (Exception ex)
        {
            StatusBar = "关闭运维通道失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedServiceChanged(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        // "name  TYPE ip:port" → 解析预填
        var m = System.Text.RegularExpressions.Regex.Match(value, @"^(.+?)\s+([A-Z]+)\s+([\d\.]+):(\d+)$");
        if (m.Success)
        {
            ServiceType = m.Groups[2].Value;
            ServiceIp = m.Groups[3].Value;
            ServicePort = m.Groups[4].Value;
            TunnelDeviceName = TunnelDeviceName; // no-op 保持绑定
        }
    }

    partial void OnServiceTypeChanged(string value)
    {
        ServicePort = value.Trim().ToUpperInvariant() switch
        {
            "SSH" => "22",
            "SFTP" => "22",
            "TELNET" => "23",
            "HTTP" => "80",
            "HTTPS" => "443",
            "FTP" => "21",
            "RDP" => "3389",
            "ADB" => "5555",
            "TFTP" => "69",
            "RTSP" => "554",
            _ => ServicePort,
        };
    }

    [RelayCommand]
    private async Task CreateTunnelAsync()
    {
        if (string.IsNullOrWhiteSpace(TunnelProductKey) || string.IsNullOrWhiteSpace(TunnelDeviceName))
        {
            StatusBar = "请先选择设备";
            return;
        }
        if (!int.TryParse(ServicePort, out var sport) || sport is <= 0 or > 65535)
        {
            StatusBar = "服务端口无效";
            return;
        }
        int.TryParse(LocalPort, out var lport);

        IsBusy = true;
        StatusBar = "正在建立隧道…";
        try
        {
            var client = BuildClient();
            // best-effort 开启远程调试（与原软件一致）
            await client.EnableRemoteDebugAsync(TunnelProductKey, TunnelDeviceName);

            var session = new NativeTunnelSession(
                AppServices.Log,
                AppServices.CreateRpc(),
                TunnelProductKey, TunnelDeviceName, ServiceType, ServiceType,
                string.IsNullOrWhiteSpace(ServiceIp) ? "127.0.0.1" : ServiceIp, sport, lport);
            var item = new TunnelItemViewModel(session, client, RemoveTunnel);
            Tunnels.Add(item);
            await session.StartAsync();
            StatusBar = $"隧道已创建: {TunnelDeviceName} {ServiceType} {ServiceIp}:{sport} → 127.0.0.1:{session.LocalPort}";
        }
        catch (Exception ex)
        {
            StatusBar = "隧道创建失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    private void RemoveTunnel(TunnelItemViewModel item) => Tunnels.Remove(item);

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}

/// <summary>隧道行 VM（原生隧道）。</summary>
public partial class TunnelItemViewModel : ObservableObject
{
    private readonly NativeTunnelSession _session;
    private readonly AliyunAgentClient _client;
    private readonly Action<TunnelItemViewModel> _remove;

    public string Device => _session.DeviceName;
    public string ServiceType => _session.ServiceType;
    public string Target => $"{_session.ServiceIp}:{_session.ServicePort}";
    public string StartTime => DateTime.Now.ToString("HH:mm:ss");

    public string State { get; private set; } = "启动中";
    public string LocalDisplay => _session.LocalPort > 0 ? $"127.0.0.1:{_session.LocalPort}" : "-";
    public string StatusMessage { get; private set; } = "启动中…";

    public bool CanOpenTerminal => State == "已连接" && !(_session.ServiceType is "HTTP" or "HTTPS" or "TFTP" or "RTSP");
    public bool CanOpenBrowser => State == "已连接" && _session.ServiceType is "HTTP" or "HTTPS";
    public bool CanStop => State is "启动中" or "已连接";

    public TunnelItemViewModel(NativeTunnelSession session, AliyunAgentClient client, Action<TunnelItemViewModel> remove)
    {
        _session = session;
        _client = client;
        _remove = remove;
        _session.StatusChanged += msg => Application.Current?.Dispatcher.Invoke(() =>
        {
            StatusMessage = msg;
            if (msg.Contains("本地监听")) State = "已连接";
            else if (msg.StartsWith("隧道错误") || msg.Contains("失败")) State = "失败";
            else if (msg == "已停止") State = "已停止";
            Refresh();
        });
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(LocalDisplay));
        OnPropertyChanged(nameof(StatusMessage));
        OnPropertyChanged(nameof(CanOpenTerminal));
        OnPropertyChanged(nameof(CanOpenBrowser));
        OnPropertyChanged(nameof(CanStop));
    }

    [RelayCommand]
    private void CopyLocal()
    {
        if (_session.LocalPort > 0) Clipboard.SetText($"127.0.0.1:{_session.LocalPort}");
    }

    [RelayCommand]
    private void OpenTerminal() =>
        AppServices.Launcher.OpenTerminal(_session.ServiceType, "127.0.0.1", _session.LocalPort);

    [RelayCommand]
    private void OpenBrowser() =>
        AppServices.Launcher.OpenUrl(_session.ServiceType == "HTTPS"
            ? $"https://127.0.0.1:{_session.LocalPort}"
            : $"http://127.0.0.1:{_session.LocalPort}");

    [RelayCommand]
    private async Task StopAsync()
    {
        // best-effort 关闭云端运维通道
        _ = _client.DisableRemoteDebugAsync(_session.ProductKey, _session.DeviceName);
        await _session.StopAsync();
        Refresh();
    }
}
