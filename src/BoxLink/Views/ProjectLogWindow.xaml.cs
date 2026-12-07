using System.Collections.Specialized;
using System.Windows;
using BoxLink.ViewModels;

namespace BoxLink.Views;

/// <summary>项目独立滚动日志窗口：实时追加该项目自己的隧道/映射消息（含历史）。</summary>
public partial class ProjectLogWindow : Window
{
    private readonly ProjectItemViewModel _item;

    public ProjectLogWindow(ProjectItemViewModel item)
    {
        InitializeComponent();
        _item = item;
        Title = $"[{item.Name}] 运行日志";

        foreach (var line in item.LogLines) TbLog.AppendText(line + Environment.NewLine);
        // 布局完成后再滚到底（构造时滚动可能不生效）
        Loaded += (_, _) => TbLog.ScrollToEnd();

        item.LogAppended += OnLogAppended;
        item.LogLines.CollectionChanged += OnCollectionChanged;
        Closed += (_, _) =>
        {
            item.LogAppended -= OnLogAppended;
            item.LogLines.CollectionChanged -= OnCollectionChanged;
        };
    }

    private void OnLogAppended(string line)
    {
        TbLog.AppendText(line + Environment.NewLine);
        TbLog.ScrollToEnd();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 滚动窗口裁剪旧行时同步移除文本头部
        if (e.Action != NotifyCollectionChangedAction.Remove) return;
        var removed = e.OldItems?.Count ?? 0;
        var text = TbLog.Text;
        for (int i = 0; i < removed && text.Length > 0; i++)
        {
            var idx = text.IndexOf('\n');
            text = idx < 0 ? "" : text[(idx + 1)..];
        }
        TbLog.Text = text;
    }
}
