using System.Globalization;
using System.Windows;
using System.Windows.Data;
using BoxLink.Models;

namespace BoxLink.Converters;

/// <summary>设备在线状态 → 颜色点。</summary>
public class OnlineStateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var online = value is bool b && b;
        return online
            ? System.Windows.Media.Brushes.Green
            : System.Windows.Media.Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>隧道状态 → 颜色点。</summary>
public class TunnelStateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not TunnelState s) return System.Windows.Media.Brushes.Gray;
        return s switch
        {
            TunnelState.Starting => System.Windows.Media.Brushes.Orange,
            TunnelState.Active => System.Windows.Media.Brushes.Green,
            TunnelState.Stopping => System.Windows.Media.Brushes.Orange,
            TunnelState.Failed => System.Windows.Media.Brushes.Red,
            _ => System.Windows.Media.Brushes.Gray,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>布尔值 → 控件可见性（按钮动态显隐）。</summary>
public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>通道状态字符串（ONLINE/online/offline/未找到…）→ 颜色点。</summary>
public class StringStateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = (value as string)?.Trim().ToLowerInvariant() ?? "";
        if (s == "online") return System.Windows.Media.Brushes.Green;
        if (s == "offline") return System.Windows.Media.Brushes.Red;
        if (s.Length == 0) return System.Windows.Media.Brushes.Gray;
        if (s == "unactive") return System.Windows.Media.Brushes.DarkOrange;
        return System.Windows.Media.Brushes.SlateGray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>项目隧道状态（未启动/启动中/运行中/已停止/失败）→ 颜色点。</summary>
public class ProjectStateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = (value as string) ?? "";
        return s switch
        {
            "运行中" => System.Windows.Media.Brushes.Green,
            "启动中" => System.Windows.Media.Brushes.Orange,
            "失败" => System.Windows.Media.Brushes.Red,
            "已停止" => System.Windows.Media.Brushes.Gray,
            _ => System.Windows.Media.Brushes.Gray,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>null → Collapsed（选中项目详情面板显隐）。</summary>
public class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
