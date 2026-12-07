using System.Windows;
using System.Windows.Controls;
using BoxLink.Services;
using BoxLink.ViewModels;

namespace BoxLink.Views;

/// <summary>透传页签：设备搜索 + 原生隧道管理。凭据统一使用『全局设置-阿里云连接设置』。</summary>
public partial class RemoteAssistView : UserControl
{
    private readonly RemoteAssistViewModel _vm = new();
    private bool _loaded;

    public RemoteAssistView()
    {
        InitializeComponent();
        DataContext = _vm;

        // 日志订阅（事件在后台线程触发，需调度到 UI）
        var log = AppServices.Log;
        foreach (var line in log.Snapshot()) AppendLog(line);
        log.LineAdded += line => Dispatcher.BeginInvoke(() => AppendLog(line));

        // 首次显示时自动加载产品列表（凭据来自全局设置）
        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            _vm.LoadProductsCommand.Execute(null);
        };
    }

    private void AppendLog(string line)
    {
        TbLog.AppendText(line + Environment.NewLine);
        TbLog.ScrollToEnd();
        // 超长截断，避免内存无限增长
        if (TbLog.LineCount > 3000)
        {
            TbLog.Text = TbLog.Text[(TbLog.Text.IndexOf('\n') + 1)..];
        }
    }

    private void TbSearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            _vm.QueryDevicesCommand.Execute(null);
            e.Handled = true;
        }
    }
}
