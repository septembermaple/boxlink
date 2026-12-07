using System.Collections.ObjectModel;
using System.IO;
using BoxLink.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BoxLink.ViewModels;

/// <summary>无痕浏览器下拉项。</summary>
public class BrowserOption
{
    /// <summary>浏览器 exe 完整路径；空 = 自动探测。</summary>
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>全局设置页：阿里云连接凭据 + Gitee 账号 + 无痕浏览器（密码 DPAPI 加密保存）。</summary>
public partial class GlobalSettingsViewModel : ObservableObject
{
    [ObservableProperty] private string _accessKeyId = "";
    [ObservableProperty] private string _region = "cn-shanghai";
    [ObservableProperty] private string _giteeUsername = "";
    [ObservableProperty] private string _docsUrl = "";
    [ObservableProperty] private string _statusBar = "就绪";
    [ObservableProperty] private string _giteeStatus = "";
    [ObservableProperty] private bool _isBusy;

    /// <summary>无痕浏览器选项（第 0 项 = 自动探测）。</summary>
    public ObservableCollection<BrowserOption> BrowserOptions { get; } = new();
    [ObservableProperty] private BrowserOption? _selectedBrowser;

    // 密码框的值由 View 代码-behind 填充/读取（PasswordBox 不支持直接绑定）
    public string AccessKeySecret { get; set; } = "";
    public string GiteePassword { get; set; } = "";

    public GlobalSettingsViewModel()
    {
        var s = AppServices.Config.Settings;
        _accessKeyId = s.AccessKeyId;
        _region = s.Region;
        _giteeUsername = s.GiteeUsername;
        _docsUrl = s.DocsUrl;
        InitBrowserOptions(s.PrivateBrowserPath);
        RefreshGiteeStatus();
    }

    private void InitBrowserOptions(string currentPath)
    {
        BrowserOptions.Add(new BrowserOption { Path = "", Name = "自动探测（Edge 优先）" });
        foreach (var b in ExternalLauncher.DetectBrowsers())
            BrowserOptions.Add(new BrowserOption { Path = b.Exe, Name = $"{b.Name}  —  {b.Exe}" });
        if (!string.IsNullOrWhiteSpace(currentPath) && BrowserOptions.All(x => x.Path != currentPath))
            BrowserOptions.Add(new BrowserOption { Path = currentPath, Name = "自定义  —  " + currentPath });
        SelectedBrowser = BrowserOptions.FirstOrDefault(x => x.Path == currentPath) ?? BrowserOptions[0];
    }

    private void RefreshGiteeStatus()
    {
        var cookieFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink", "gitee-cookies.dat");
        GiteeStatus = File.Exists(cookieFile)
            ? "已有保存的登录 Cookie（可直接刷新项目列表）"
            : "尚未登录：请点击『登录 Gitee』（或先保存账号密码，登录时自动填表）";
    }

    [RelayCommand]
    private void SaveSettings()
    {
        var s = AppServices.Config.Settings;
        s.AccessKeyId = AccessKeyId?.Trim() ?? "";
        s.Region = Region ?? "cn-shanghai";
        s.GiteeUsername = GiteeUsername?.Trim() ?? "";
        s.DocsUrl = string.IsNullOrWhiteSpace(DocsUrl) ? s.DocsUrl : DocsUrl.Trim();
        s.PrivateBrowserPath = SelectedBrowser?.Path ?? "";
        // 密码留空 = 不修改已保存密码
        if (!string.IsNullOrEmpty(AccessKeySecret)) AppServices.Config.SetSecret(AccessKeySecret);
        if (!string.IsNullOrEmpty(GiteePassword)) AppServices.Config.SetGiteePassword(GiteePassword);
        AppServices.Config.Save();
        StatusBar = "全局设置已保存（Secret/密码留空表示不修改）";
        RefreshGiteeStatus();
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        // 先把当前 UI 值生效（不落盘），便于改完直接测
        var s = AppServices.Config.Settings;
        s.AccessKeyId = AccessKeyId?.Trim() ?? "";
        s.Region = Region ?? "cn-shanghai";
        if (!string.IsNullOrEmpty(AccessKeySecret)) AppServices.Config.SetSecret(AccessKeySecret);

        IsBusy = true;
        StatusBar = "正在测试连接…";
        try
        {
            var n = await AppServices.CreateClient().TestConnectionAsync();
            StatusBar = $"连接成功，产品数: {n}";
        }
        catch (Exception ex)
        {
            StatusBar = "连接失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task LoginGiteeAsync()
    {
        // 先保存账号（自动填表用）
        var s = AppServices.Config.Settings;
        s.GiteeUsername = GiteeUsername?.Trim() ?? "";
        if (!string.IsNullOrEmpty(GiteePassword)) AppServices.Config.SetGiteePassword(GiteePassword);
        AppServices.Config.Save();

        IsBusy = true;
        try
        {
            var ok = await AppServices.Gitee.LoginAsync(msg => StatusBar = msg);
            StatusBar = ok ? "Gitee 登录成功，Cookie 已保存" : "登录未完成";
            RefreshGiteeStatus();
        }
        catch (Exception ex)
        {
            StatusBar = "登录失败: " + FirstLine(ex.Message);
            AppServices.Log.Error(ex.Message);
        }
        finally { IsBusy = false; }
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}
