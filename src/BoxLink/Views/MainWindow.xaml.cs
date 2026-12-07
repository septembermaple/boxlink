using System.ComponentModel;
using System.Windows;
using BoxLink.Services;

namespace BoxLink.Views;

/// <summary>主窗口：仅承载页签与窗口尺寸记忆。</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var s = AppServices.Config.Settings;
        if (s.WindowLeft.HasValue) Left = s.WindowLeft.Value;
        if (s.WindowTop.HasValue) Top = s.WindowTop.Value;
        Width = s.WindowWidth;
        Height = s.WindowHeight;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var s = AppServices.Config.Settings;
        if (WindowState == WindowState.Normal)
        {
            s.WindowLeft = Left;
            s.WindowTop = Top;
            s.WindowWidth = Width;
            s.WindowHeight = Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;
        try { AppServices.Config.Save(); } catch { }
        base.OnClosing(e);
    }
}
