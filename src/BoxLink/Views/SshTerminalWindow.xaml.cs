using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Renci.SshNet;

namespace BoxLink.Views;

/// <summary>
/// 软件内嵌 SSH 终端窗口：复用项目运行中的 SSH 会话开 ShellStream，
/// 自动带密码登录（无需 plink/手动输入）。输出区显示回显，底部输入命令回车执行。
/// </summary>
public partial class SshTerminalWindow : Window
{
    private readonly ShellStream _shell;
    private volatile bool _closed;

    public SshTerminalWindow(string title, SshClient ssh, string user)
    {
        InitializeComponent();
        Title = title;

        _shell = ssh.CreateShellStream("xterm-256color", 110, 34, 0, 0, 5000);
        AppendOutput($"已连接 {user}（经隧道；输入命令后回车执行，窗口关闭不影响隧道）\r\n\r\n");
        _ = ReadLoopAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _shell.Dispose(); } catch { }
        };
    }

    /// <summary>后台读循环：ShellStream 输出 → 输出区（跨版本稳定，不用事件 API）。</summary>
    private async Task ReadLoopAsync()
    {
        var buf = new byte[4096];
        while (!_closed)
        {
            try
            {
                var n = await Task.Run(() => _shell.Read(buf, 0, buf.Length));
                if (n <= 0) break;
                var text = Encoding.UTF8.GetString(buf, 0, n);
                Application.Current?.Dispatcher.BeginInvoke(() => AppendOutput(text));
            }
            catch
            {
                break;
            }
        }
        if (!_closed)
            Application.Current?.Dispatcher.BeginInvoke(() =>
                AppendOutput("\r\n[SSH 会话已断开——重新启动项目后关闭本窗口再重新打开]\r\n"));
    }

    private static string StripAnsi(string s) => Regex.Replace(s,
        "\x1b\\[[0-9;?]*[A-Za-z]|\x1b\\][^\x07]*\x07|\x1b[()][0-9A-B]", "");

    private void AppendOutput(string text)
    {
        TbOutput.AppendText(StripAnsi(text));
        TbOutput.ScrollToEnd();
    }

    private void Send()
    {
        var cmd = TbInput.Text;
        TbInput.Clear();
        try
        {
            _shell.WriteLine(cmd + "\n");
        }
        catch (Exception ex)
        {
            AppendOutput($"\r\n[发送失败: {ex.Message}（SSH 会话可能已断开，请重新启动项目后重开终端）]\r\n");
        }
    }

    private void TbInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Send();
            e.Handled = true;
        }
    }

    private void TbInput_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 输入框获得焦点时保持光标在输出区底部滚动
        TbOutput.ScrollToEnd();
    }

    private void BtnSend_Click(object sender, RoutedEventArgs e) => Send();
}
