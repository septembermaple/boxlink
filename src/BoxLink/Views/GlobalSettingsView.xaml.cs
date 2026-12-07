using System.Windows;
using System.Windows.Controls;
using BoxLink.Services;
using BoxLink.ViewModels;

namespace BoxLink.Views;

/// <summary>全局设置页签：PasswordBox 值传递（不从配置回显明文密码）。</summary>
public partial class GlobalSettingsView : UserControl
{
    private readonly GlobalSettingsViewModel _vm = new();

    public GlobalSettingsView()
    {
        InitializeComponent();
        DataContext = _vm;
        PbSecret.PasswordChanged += (_, _) => _vm.AccessKeySecret = PbSecret.Password;
        PbGitee.PasswordChanged += (_, _) => _vm.GiteePassword = PbGitee.Password;
    }
}
