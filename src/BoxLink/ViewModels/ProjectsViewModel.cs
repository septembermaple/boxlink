using System.Collections.ObjectModel;
using System.Windows;
using BoxLink.Models;
using BoxLink.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Renci.SshNet;

namespace BoxLink.ViewModels;

/// <summary>端口映射行 VM（包装 ForwardRule，供 DataGrid 双向编辑）。</summary>
public partial class ForwardRuleViewModel : ObservableObject
{
    public ForwardRule Rule { get; }

    public ForwardRuleViewModel() : this(new ForwardRule()) { }
    public ForwardRuleViewModel(ForwardRule rule) => Rule = rule;

    public string Name { get => Rule.Name; set { Rule.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsWeb)); } }

    /// <summary>设备侧协议 http/https（"无痕打开"按此生成地址）。</summary>
    public string Protocol
    {
        get => string.IsNullOrWhiteSpace(Rule.Protocol) ? "http" : Rule.Protocol;
        set { Rule.Protocol = value; OnPropertyChanged(); }
    }

    public int LocalPort { get => Rule.LocalPort; set { Rule.LocalPort = value; OnPropertyChanged(); } }
    public string RemoteHost { get => Rule.RemoteHost; set { Rule.RemoteHost = value; OnPropertyChanged(); } }
    public int RemotePort { get => Rule.RemotePort; set { Rule.RemotePort = value; OnPropertyChanged(); } }
    public bool Enabled { get => Rule.Enabled; set { Rule.Enabled = value; OnPropertyChanged(); } }

    private int? _ephemeralPort;

    /// <summary>运行时临时端口（本地端口被占用时自动分配）；null = 使用配置的本地端口。</summary>
    public int? EphemeralPort
    {
        get => _ephemeralPort;
        set { _ephemeralPort = value; OnPropertyChanged(); OnPropertyChanged(nameof(ActualPortText)); }
    }

    /// <summary>列表中"临时端口"列的显示文本。</summary>
    public string ActualPortText => EphemeralPort.HasValue ? EphemeralPort.Value.ToString() : "—";

    /// <summary>名称标注含 Web 时显示"无痕打开"按钮。</summary>
    public bool IsWeb => (Rule.Name ?? "").IndexOf("Web", StringComparison.OrdinalIgnoreCase) >= 0;

    [RelayCommand]
    private void OpenInPrivate()
    {
        // 优先使用实际绑定端口（配置端口被占用时换的临时端口）
        var port = EphemeralPort ?? LocalPort;
        if (port <= 0 || RemotePort <= 0) return;
        var scheme = string.Equals(Protocol, "https", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        AppServices.Launcher.OpenUrlPrivate($"{scheme}://127.0.0.1:{port}");
    }
}

/// <summary>功能页项目行 VM：文档信息 + 连接配置编辑 + 隧道运行状态。</summary>
public partial class ProjectItemViewModel : ObservableObject
{
    public ProjectProfile Profile { get; }
    private readonly ProjectProfileService _profiles;
    private readonly ProjectsViewModel _parent;

    public ProjectItemViewModel(ProjectProfile profile, ProjectProfileService profiles, ProjectsViewModel parent)
    {
        Profile = profile;
        _profiles = profiles;
        _parent = parent;
        _address = profile.Address;
        _deviceName = profile.DeviceName;
        _sshUser = profile.SshUser;
        _sshHost = string.IsNullOrWhiteSpace(profile.SshHost) ? "127.0.0.1" : profile.SshHost;
        _sshPort = profile.SshPort > 0 ? profile.SshPort : 22;
        _sshPassword = profiles.GetSshPassword(profile);
        Forwards = new ObservableCollection<ForwardRuleViewModel>(profile.Forwards.Select(f => new ForwardRuleViewModel(f)));
        SortForwards();
    }

    /// <summary>每项目独立日志缓冲（滚动窗口，最多 600 行；日志窗口实时追加）。</summary>
    public ObservableCollection<string> LogLines { get; } = new();
    public event Action<string>? LogAppended;

    public void AppendLog(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {msg}";
        LogLines.Add(line);
        while (LogLines.Count > 600) LogLines.RemoveAt(0);
        LogAppended?.Invoke(line);
    }

    private Views.ProjectLogWindow? _logWindow;

    /// <summary>打开该项目独立的滚动日志窗口（同项目重复点击只激活已有窗口）。</summary>
    [RelayCommand]
    private void OpenLog()
    {
        if (_logWindow is { IsLoaded: true })
        {
            _logWindow.Activate();
            return;
        }
        _logWindow = new Views.ProjectLogWindow(this);
        _logWindow.Show();
    }

    public string Name => Profile.ProjectName;
    public string Jetlinks => Profile.Jetlinks;
    public string LocalVersion => Profile.LocalVersion;
    public string UpdatedAt => Profile.UpdatedAt;

    [ObservableProperty] private string _address;
    [ObservableProperty] private string _deviceName;
    [ObservableProperty] private string _sshUser;

    /// <summary>SSH 转发目标 IP（设备侧视角，默认 127.0.0.1=设备本机；可填网关同网段其他设备）。</summary>
    [ObservableProperty] private string _sshHost = "127.0.0.1";

    /// <summary>设备侧 SSH 服务端口（可按项目改，默认 22）。</summary>
    [ObservableProperty] private int _sshPort;

    /// <summary>SSH 密码（明文显示与编辑；保存配置时经 SyncToProfile 加密存盘）。</summary>
    [ObservableProperty] private string _sshPassword = "";

    /// <summary>SSH 隧道的本地端口（3333 顺延分配；0=未运行）。</summary>
    [ObservableProperty] private int _sshTunnelPort;

    partial void OnSshTunnelPortChanged(int value) => OnPropertyChanged(nameof(SshTunnelPortText));

    /// <summary>列表"SSH隧道"列显示文本。</summary>
    public string SshTunnelPortText => SshTunnelPort > 0 ? $"127.0.0.1:{SshTunnelPort}" : "—";

    [ObservableProperty] private string _dataChannel = "";
    [ObservableProperty] private string _opsChannel = "";
    [ObservableProperty] private string _state = "未启动";
    [ObservableProperty] private string _stateMessage = "";

    /// <summary>数据通道在线才允许关闭运维通道（与透传页规则一致）。</summary>
    public bool CanDisableOps => string.Equals(DataChannel, "ONLINE", StringComparison.OrdinalIgnoreCase);

    /// <summary>运行中才可打开 SSH 终端（需要隧道本地端口）。</summary>
    public bool CanOpenSshTerminal => State == "运行中" && _parent.GetSshTunnelPort(this) > 0;

    /// <summary>运行中才可打开 SSH 终端（需要隧道本地端口）。</summary>
    [RelayCommand]
    private void OpenSshTerminal()
    {
        var (tunnelPort, keyPath, ssh) = _parent.GetTerminalAccess(this);
        if (tunnelPort <= 0)
        {
            StateMessage = $"[{Name}] 隧道未就绪，无法打开 SSH 终端";
            return;
        }
        if (string.IsNullOrWhiteSpace(SshUser))
        {
            StateMessage = $"[{Name}] 未配置 SSH 用户名";
            return;
        }
        // ssh.exe 稳定模式：外部免密终端（密钥已注入设备）；否则内嵌窗口（SSH.NET 会话）
        if (keyPath is not null)
        {
            AppServices.Launcher.OpenSshTerminalExe(SshUser, tunnelPort, keyPath);
            return;
        }
        if (ssh is null || !ssh.IsConnected)
        {
            StateMessage = $"[{Name}] SSH 会话未就绪";
            return;
        }
        try
        {
            var win = new Views.SshTerminalWindow(
                $"{SshUser}@{DeviceName}  (隧道 127.0.0.1:{tunnelPort})", ssh, SshUser);
            win.Show();
        }
        catch (Exception ex)
        {
            SetState(State, $"[{Name}] 打开终端失败: {FirstLine(ex.Message)}");
        }
    }

    /// <summary>运行中/启动中的项目（置顶显示，不受筛选影响）。</summary>
    public bool IsRunning => State is "运行中" or "启动中";

    partial void OnDataChannelChanged(string value) => OnPropertyChanged(nameof(CanDisableOps));

    public ObservableCollection<ForwardRuleViewModel> Forwards { get; }

    public bool HasPassword => !string.IsNullOrEmpty(Profile.SshPasswordProtected);

    public bool CanStart => State is "未启动" or "已停止" or "失败";
    public bool CanStop => State is "启动中" or "运行中";

    /// <summary>地址列第一行（设备名搜索实际使用的关键字）。</summary>
    public string SearchKeyword => (Address ?? "").Split('\n')
        .Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? DeviceName ?? "";

    public void SyncToProfile()
    {
        Profile.Address = Address ?? "";
        Profile.DeviceName = DeviceName ?? "";
        Profile.SshUser = SshUser ?? "";
        Profile.SshHost = string.IsNullOrWhiteSpace(SshHost) ? "127.0.0.1" : SshHost.Trim();
        Profile.SshPort = SshPort is >= 1 and <= 65535 ? SshPort : 22;
        Profile.Forwards = Forwards
            .Where(f => f.LocalPort > 0 || f.RemotePort > 0)
            .Select(f => f.Rule).ToList();
        SetPassword(SshPassword);
        OnPropertyChanged(nameof(HasPassword));
    }

    public void UpdateDocFields(ProjectDocInfo info)
    {
        Profile.Address = info.Address;
        Profile.Jetlinks = info.Jetlinks;
        Profile.LocalVersion = info.LocalVersion;
        Profile.UpdatedAt = info.UpdatedAt;
        Address = info.Address;
        OnPropertyChanged(nameof(Jetlinks));
        OnPropertyChanged(nameof(LocalVersion));
        OnPropertyChanged(nameof(UpdatedAt));
    }

    public void ReloadFromProfile()
    {
        Address = Profile.Address;
        DeviceName = Profile.DeviceName;
        SshUser = Profile.SshUser;
        SshHost = string.IsNullOrWhiteSpace(Profile.SshHost) ? "127.0.0.1" : Profile.SshHost;
        SshPassword = GetPasswordDecrypted();
        SshPort = Profile.SshPort > 0 ? Profile.SshPort : 22;
        Forwards.Clear();
        foreach (var f in Profile.Forwards) Forwards.Add(new ForwardRuleViewModel(f));
        SortForwards();
        OnPropertyChanged(nameof(Jetlinks));
        OnPropertyChanged(nameof(LocalVersion));
        OnPropertyChanged(nameof(UpdatedAt));
        OnPropertyChanged(nameof(HasPassword));
    }

    /// <summary>Web 名称的映射排前面（其它保持原相对顺序）。</summary>
    private void SortForwards()
    {
        var ordered = Forwards.OrderByDescending(f => f.IsWeb).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var cur = Forwards.IndexOf(ordered[i]);
            if (cur != i) Forwards.Move(cur, i);
        }
    }

    public void SetPassword(string plain) => _profiles.SetSshPassword(Profile, plain);
    public string GetPasswordDecrypted() => _profiles.GetSshPassword(Profile);

    public void SetState(string state, string? message = null)
    {
        State = state;
        if (message is not null) StateMessage = message;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanOpenSshTerminal));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
    }

    /// <summary>清空运行时临时端口显示（停止隧道后调用）。</summary>
    public void ClearEphemeralPorts()
    {
        foreach (var f in Forwards) f.EphemeralPort = null;
        SshTunnelPort = 0;
    }

    [RelayCommand]
    private Task StartAsync() => _parent.StartProjectAsync(this);

    [RelayCommand]
    private Task StopAsync() => _parent.StopProjectAsync(this);

    /// <summary>刷新本项目设备的数据/运维通道状态（右键菜单与刷新按钮共用）。</summary>
    public async Task RefreshStatusAsync(int retries = 0, int delayMs = 2500)
    {
        var kw = SearchKeyword;
        if (string.IsNullOrWhiteSpace(kw)) return;
        for (int attempt = 0; attempt <= retries; attempt++)
        {
            try
            {
                var r = await AppServices.CreateClient().GetDevicesAsync(null, 1, 10, kw);
                var dev = r.Devices.FirstOrDefault(d => d.DeviceName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                          ?? r.Devices.FirstOrDefault();
                if (dev is null)
                {
                    DataChannel = OpsChannel = "未找到";
                    return;
                }
                DataChannel = dev.Status;
                OpsChannel = dev.StatusRemoteDebug;
                DeviceName = dev.DeviceName;
                Profile.DeviceName = dev.DeviceName;
                Profile.ProductKey = dev.ProductKey;
                // 开启运维通道指令下发后云端状态传播有延迟：仍 offline 且还有重试次数时等待重查
                if (attempt < retries && string.Equals(OpsChannel, "offline", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Delay(delayMs);
                    continue;
                }
                return;
            }
            catch (Exception ex)
            {
                if (attempt >= retries)
                {
                    AppServices.Log.Warn($"[{Name}] 状态查询失败: {FirstLine(ex.Message)}");
                    return;
                }
                await Task.Delay(delayMs);
            }
        }
    }

    /// <summary>开启运维通道（右键菜单）。云端状态传播有延迟：带重试刷新，直到显示 online。</summary>
    [RelayCommand]
    private async Task EnableOpsAsync()
    {
        try
        {
            StateMessage = $"[{Name}] 正在开启运维通道…";
            await AppServices.CreateClient().EnableRemoteDebugAsync(Profile.ProductKey, Profile.DeviceName);
            StateMessage = $"[{Name}] 运维通道开启指令已下发，正在等待云端生效…";
            await RefreshStatusAsync(retries: 3, delayMs: 2500);
            StateMessage = string.Equals(OpsChannel, "online", StringComparison.OrdinalIgnoreCase)
                ? $"[{Name}] 运维通道已开启"
                : $"[{Name}] 开启指令已下发（云端状态传播延迟，可稍后点『刷新设备状态』确认）";
        }
        catch (Exception ex)
        {
            SetState(State, $"开启运维通道失败: {FirstLine(ex.Message)}");
        }
    }

    /// <summary>关闭运维通道（右键菜单，数据通道离线时置灰不可用）。
    /// 注意：关闭运维通道会使该设备所有远程调试会话断开 —— 若项目隧道在运行则联动停止。</summary>
    [RelayCommand]
    private async Task DisableOpsAsync()
    {
        if (!CanDisableOps)
        {
            StateMessage = $"[{Name}] 设备数据通道离线（{DataChannel}），无法关闭运维通道";
            return;
        }
        try
        {
            StateMessage = $"[{Name}] 正在关闭运维通道…";
            await AppServices.CreateClient().DisableRemoteDebugAsync(Profile.ProductKey, Profile.DeviceName);
            // 联动：隧道经运维通道承载，关闭后会话必死 —— 停止并提示重新启动
            if (CanStop)
            {
                await _parent.StopProjectAsync(this);
                SetState("已停止", $"[{Name}] 运维通道已关闭，隧道已联动停止（重新开启运维通道后请再点『启动』）");
            }
            else
            {
                StateMessage = $"[{Name}] 运维通道关闭指令已下发，正在刷新状态…";
                await RefreshStatusAsync(retries: 2);
            }
        }
        catch (Exception ex)
        {
            SetState(State, $"关闭运维通道失败: {FirstLine(ex.Message)}");
        }
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}

/// <summary>功能页总编排：Gitee 文档抓取 → 项目列表 → 连接配置 → 批量隧道。</summary>
public partial class ProjectsViewModel : ObservableObject
{
    private readonly Dictionary<ProjectItemViewModel, ProjectTunnelRunner> _runners = new();

    public ObservableCollection<ProjectItemViewModel> Projects { get; } = new();
    [ObservableProperty] private ProjectItemViewModel? _selectedProject;
    [ObservableProperty] private string _statusBar = "点击『刷新项目列表』从 Gitee 文档加载项目";
    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _isBusy;

    /// <summary>当前实例（供应用退出时清理运行中的隧道）。</summary>
    public static ProjectsViewModel? Instance { get; private set; }

    public ProjectsViewModel()
    {
        Instance = this;
        RebuildItems();
        ApplyFilter();
    }

    // ---------- 搜索过滤 ----------

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    private string _lastFilter = "\u0001";

    /// <summary>按项目名 / 地址（设备关键字）/ 设备名 过滤；运行中的项目不受筛选影响。force=true 时强制重建视图设置。</summary>
    private void ApplyFilter(bool force = false)
    {
        var kw = (FilterText ?? "").Trim();
        if (!force && string.Equals(kw, _lastFilter, StringComparison.Ordinal)) return;
        _lastFilter = kw;

        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(Projects);
        view.Filter = o => o is ProjectItemViewModel p &&
            (p.IsRunning ||
             string.IsNullOrEmpty(kw) ||
             p.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
             (p.Address ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase) ||
             (p.DeviceName ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase));
        // 运行中的项目固定置顶（live sorting：状态变化自动重排）
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(
            nameof(ProjectItemViewModel.IsRunning), System.ComponentModel.ListSortDirection.Descending));
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(
            nameof(ProjectItemViewModel.Name), System.ComponentModel.ListSortDirection.Ascending));
        if (view is System.Windows.Data.ListCollectionView lcv)
        {
            lcv.IsLiveSorting = true;
            lcv.LiveSortingProperties.Clear();
            lcv.LiveSortingProperties.Add(nameof(ProjectItemViewModel.IsRunning));
        }
    }

    // ---------- 项目列表构建 ----------

    private void RebuildItems()
    {
        // 重建行 VM 时保留正在运行的隧道（按项目名迁移到新行）
        var running = _runners.ToDictionary(kv => kv.Key.Name, kv => kv.Value);
        _runners.Clear();
        Projects.Clear();
        foreach (var p in AppServices.Profiles.Store.Profiles)
        {
            var item = new ProjectItemViewModel(p, AppServices.Profiles, this);
            // 状态在 Add 之前设置，保证置顶排序在插入时即生效
            if (running.TryGetValue(p.ProjectName, out var runner))
            {
                _runners[item] = runner;
                // 迁移临时端口显示
                foreach (var (rule, actual) in runner.BoundForwards)
                {
                    var vm = item.Forwards.FirstOrDefault(v => ReferenceEquals(v.Rule, rule));
                    if (vm is not null && actual != rule.LocalPort) vm.EphemeralPort = actual;
                }
                item.SetState("运行中", "（隧道保持运行）");
            }
            Projects.Add(item);
        }
        ApplyFilter(force: true);
    }

    // ---------- 默认端口映射 ----------

    /// <summary>默认端口映射集合（与参考软件一致，用于自动生成连接配置）。</summary>
    private static List<ForwardRule> MakeDefaultForwards() => new()
    {
        new ForwardRule { Name = "TDengine", LocalPort = 6041, RemoteHost = "127.0.0.1", RemotePort = 6041, Enabled = true },
        new ForwardRule { Name = "MySQL", LocalPort = 3306, RemoteHost = "127.0.0.1", RemotePort = 3306, Enabled = true },
        new ForwardRule { LocalPort = 31584, RemoteHost = "127.0.0.1", RemotePort = 31584, Enabled = true },
        new ForwardRule { LocalPort = 31580, RemoteHost = "127.0.0.1", RemotePort = 31580, Enabled = true },
        new ForwardRule { Name = "Web", LocalPort = 80, RemoteHost = "127.0.0.1", RemotePort = 80, Enabled = true },
        new ForwardRule { LocalPort = 8855, RemoteHost = "127.0.0.1", RemotePort = 8855, Enabled = true },
        new ForwardRule { Name = "Web", LocalPort = 82, RemoteHost = "127.0.0.1", RemotePort = 82, Enabled = true },
        new ForwardRule { Name = "Web", LocalPort = 83, RemoteHost = "127.0.0.1", RemotePort = 83, Enabled = true },
        new ForwardRule { Name = "Web", LocalPort = 8080, RemoteHost = "127.0.0.1", RemotePort = 8080, Enabled = true },
        new ForwardRule { Name = "K8s API", LocalPort = 6443, RemoteHost = "127.0.0.1", RemotePort = 6443, Enabled = true },
        new ForwardRule { LocalPort = 28080, RemoteHost = "127.0.0.1", RemotePort = 28080, Enabled = true },
        new ForwardRule { LocalPort = 18080, RemoteHost = "127.0.0.1", RemotePort = 18080, Enabled = true },
        new ForwardRule { Name = "RabbitMQ", LocalPort = 5672, RemoteHost = "127.0.0.1", RemotePort = 5672, Enabled = true },
        new ForwardRule { Name = "RabbitMQ 管理", LocalPort = 15672, RemoteHost = "127.0.0.1", RemotePort = 15672, Enabled = true },
    };

    /// <summary>从 Gitee 文档刷新项目列表并合并进 profiles（保留已有配置）。</summary>
    [RelayCommand]
    private async Task RefreshDocAsync()
    {
        IsBusy = true;
        try
        {
            var infos = await AppServices.Gitee.FetchProjectsAsync(msg => StatusBar = msg);
            foreach (var info in infos)
            {
                var p = AppServices.Profiles.GetOrCreate(info.Name, info.Address);
                var item = Projects.FirstOrDefault(x => string.Equals(x.Name, info.Name, StringComparison.OrdinalIgnoreCase));
                p.Address = info.Address;
                p.Jetlinks = info.Jetlinks;
                p.LocalVersion = info.LocalVersion;
                p.UpdatedAt = info.UpdatedAt;
                if (item is not null) item.UpdateDocFields(info);
                if (p.Forwards.Count == 0)
                {
                    p.Forwards = MakeDefaultForwards();
                    item?.ReloadFromProfile();
                }
            }
            AppServices.Profiles.Save();
            RebuildItems();
            StatusBar = $"已加载 {infos.Count} 个项目";
        }
        catch (GiteeLoginRequiredException ex)
        {
            StatusBar = ex.Message;
        }
        catch (Exception ex)
        {
            StatusBar = "刷新失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    /// <summary>保存所有连接配置（含当前编辑中的行）。</summary>
    [RelayCommand]
    private void SaveConfig()
    {
        foreach (var item in Projects) item.SyncToProfile();
        AppServices.Profiles.Save();
        StatusBar = "连接配置已保存";
    }

    /// <summary>刷新各项目设备的数据通道/运维通道状态。</summary>
    [RelayCommand]
    private async Task RefreshDeviceStatusAsync()
    {
        if (Projects.Count == 0) { StatusBar = "项目列表为空"; return; }
        IsBusy = true;
        try
        {
            var gate = new SemaphoreSlim(4, 4);
            var tasks = Projects.Select(async item =>
            {
                try
                {
                    await gate.WaitAsync();
                    await item.RefreshStatusAsync();
                }
                finally { gate.Release(); }
            });
            await Task.WhenAll(tasks);
            AppServices.Profiles.Save();
            StatusBar = "设备状态刷新完成";
        }
        finally { IsBusy = false; }
    }

    /// <summary>全部启动：顺序启动所有可启动的项目（端口预分配避免本地端口冲突）。</summary>
    [RelayCommand]
    private async Task StartAllAsync()
    {
        var targets = Projects.Where(x => x.CanStart).ToList();
        if (targets.Count == 0)
        {
            StatusBar = "没有可启动的项目（可能都在运行中）";
            return;
        }
        foreach (var item in targets)
        {
            await StartProjectAsync(item);
        }
        StatusBar = $"全部启动流程结束（{targets.Count} 个项目）";
    }

    /// <summary>取运行中项目的 SSH 隧道本地端口（未运行返回 0）。</summary>
    public int GetSshTunnelPort(ProjectItemViewModel item) =>
        _runners.TryGetValue(item, out var r) ? r.Session?.LocalPort ?? 0 : 0;

    /// <summary>取运行中项目的 SSH 客户端（内嵌终端用）。</summary>
    public SshClient? GetSshClient(ProjectItemViewModel item) =>
        _runners.TryGetValue(item, out var r) ? r.Ssh : null;

    /// <summary>终端访问方式：ssh.exe 稳定模式返回密钥路径（外部免密终端）；否则返回 SSH.NET 会话（内嵌窗口）。</summary>
    public (int TunnelPort, string? KeyPath, SshClient? Ssh) GetTerminalAccess(ProjectItemViewModel item) =>
        _runners.TryGetValue(item, out var r)
            ? r.GetTerminalAccess()
            : (0, null, null);

    /// <summary>全部停止。</summary>
    [RelayCommand]
    private async Task StopAllAsync()
    {
        foreach (var item in Projects.Where(x => x.CanStop).ToList())
            await StopProjectAsync(item);
    }

    // ---------- 单项目启停 ----------

    public async Task StartProjectAsync(ProjectItemViewModel item)
    {
        if (!item.CanStart) return;
        item.SyncToProfile();
        AppServices.Profiles.Save();
        item.SetState("启动中", "开始启动…");
        IsBusy = true;
        try
        {
            var password = item.SshPassword;
            if (string.IsNullOrEmpty(password))
                throw new Exception("未配置 SSH 密码：请在选中项目后于下方输入并保存");
            if (string.IsNullOrWhiteSpace(item.SshUser))
                throw new Exception("未配置 SSH 用户名");
            if (item.SshPort is < 1 or > 65535)
                throw new Exception("SSH 端口无效（1-65535）");
            if (string.IsNullOrWhiteSpace(item.SearchKeyword))
                throw new Exception("未配置地址（设备名称搜索关键字）");

            // 多项目并发已验证可行（控制帧污染修复后两会话并行存活）；
            // 端口预分配确保各项目本地端口不冲突（被占用时自动换临时端口）
            var runner = new ProjectTunnelRunner(item.Name, AppServices.Log, AppServices.CreateClient());
            runner.StatusChanged += msg => Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                item.AppendLog(msg);
                item.StateMessage = msg;
                if (msg.Contains("端口映射已建立") || msg.Contains("自动重连成功"))
                    item.SetState("运行中", msg);
                else if (msg.Contains("SSH 已连接"))
                    item.SetState("运行中", msg);
                else if (msg.Contains("自动重连") || msg.Contains("SSH 会话断开"))
                    return; // 自动重连中：保持运行中状态，仅更新消息
                else if (msg.Contains("连续 5 次自动重连失败"))
                    item.SetState("失败", msg);
                else if (msg == "已停止")
                    item.SetState("已停止", msg);
            });
            _runners[item] = runner;

            // SSH 隧道本地端口预分配：从 Settings.SshLocalPortStart（默认 3333）顺延，
            // 避开已运行项目的隧道端口 → 第一个启动的项目固定 3333，第二个 3334…
            var usedSshPorts = new HashSet<int>(_runners.Values
                .Where(r => !ReferenceEquals(r, runner))
                .Select(r => r.Session?.LocalPort ?? 0)
                .Where(p => p > 0));
            var sshStart = Math.Max(1, AppServices.Config.Settings.SshLocalPortStart);
            if (sshStart > 0)
            {
                runner.SshLocalPort = ProjectTunnelRunner.FindFreePort(sshStart, usedSshPorts);
                item.SshTunnelPort = runner.SshLocalPort;
                AppServices.Log.Info($"[{item.Name}] SSH 隧道本地端口: 127.0.0.1:{runner.SshLocalPort}");
            }

            // 端口预分配：启动前就确定每条映射的绑定端口（避开已运行项目 + 系统占用），
            // 被占用的配置端口换成空闲临时端口，并立即显示到"临时端口"列
            var usedPorts = new HashSet<int>(_runners.Values
                .Where(r => !ReferenceEquals(r, runner))
                .SelectMany(r => r.BoundForwards.Values));
            foreach (var f in item.Profile.Forwards.Where(f => f.Enabled && f.LocalPort > 0 && f.RemotePort > 0))
            {
                if (usedPorts.Contains(f.LocalPort) || !ProjectTunnelRunner.IsPortFree(f.LocalPort))
                {
                    var temp = ProjectTunnelRunner.FindFreePort(ProjectTunnelRunner.LocalPortScanStart, usedPorts);
                    runner.BindPorts[f] = temp;
                    usedPorts.Add(temp);
                    var vmPre = item.Forwards.FirstOrDefault(v => ReferenceEquals(v.Rule, f));
                    if (vmPre is not null) vmPre.EphemeralPort = temp;
                    AppServices.Log.Info($"[{item.Name}] 本地端口 {f.LocalPort} 被占用，预分配临时端口 {temp}");
                }
            }

            await runner.StartAsync(item.Profile, password);
            // 回填实际绑定端口（仅与配置不同时显示；预分配阶段已设置的无需重复）
            foreach (var (rule, actual) in runner.BoundForwards)
            {
                if (actual == rule.LocalPort) continue;
                var vm = item.Forwards.FirstOrDefault(v => ReferenceEquals(v.Rule, rule));
                if (vm is not null) vm.EphemeralPort = actual;
            }
            item.SetState("运行中", "全部端口映射已建立");
            if (string.IsNullOrEmpty(item.DeviceName))
            {
                item.DeviceName = item.Profile.DeviceName;
            }
            AppServices.Profiles.Save();
        }
        catch (Exception ex)
        {
            item.SetState("失败", FirstLine(ex.Message));
            // 启动失败：清理半启动状态（不动运维通道状态）
            if (_runners.TryGetValue(item, out var runner))
            {
                await runner.StopAsync();
                _runners.Remove(item);
            }
        }
        finally { IsBusy = false; }
    }

    public async Task StopProjectAsync(ProjectItemViewModel item)
    {
        if (!_runners.TryGetValue(item, out var runner))
        {
            item.SetState("已停止", "");
            item.ClearEphemeralPorts();
            return;
        }
        item.SetState("已停止", "正在停止…");
        try
        {
            await runner.StopAsync();
        }
        finally
        {
            _runners.Remove(item);
            item.ClearEphemeralPorts();
            // 注意：不调用 DisableRemoteDebug —— 停止端口映射不应关闭运维通道
        }
    }

    /// <summary>应用退出时清理（不调 DisableRemoteDebug，保留通道状态给下次）。</summary>
    public async Task ShutdownAsync()
    {
        foreach (var r in _runners.Values)
        {
            try { await r.StopAsync(); } catch { }
        }
        _runners.Clear();
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}
