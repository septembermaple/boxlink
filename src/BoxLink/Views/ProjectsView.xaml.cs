using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using BoxLink.Services;
using BoxLink.ViewModels;

namespace BoxLink.Views;

/// <summary>功能页签：端口映射行增删等 code-behind（SSH 密码已改明文 TextBox 直接绑定 VM）。</summary>
public partial class ProjectsView : UserControl
{
    private readonly ProjectsViewModel _vm = new();

    public ProjectsView()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    private void MiAddForward_Click(object sender, RoutedEventArgs e)
        => _vm.SelectedProject?.Forwards.Add(new ForwardRuleViewModel());

    private void MiDeleteForward_Click(object sender, RoutedEventArgs e)
    {
        var item = _vm.SelectedProject;
        if (item is null) return;
        if (sender is DataGrid dg && dg.SelectedItem is ForwardRuleViewModel row)
        {
            item.Forwards.Remove(row);
            return;
        }
        // 按钮调用：删除 Forwards 网格的选中行
        if (FindForwardsGrid()?.SelectedItem is ForwardRuleViewModel sel)
            item.Forwards.Remove(sel);
    }

    private System.Windows.Controls.DataGrid? FindForwardsGrid()
        => this.FindName("ForwardsGrid") as System.Windows.Controls.DataGrid;
}
