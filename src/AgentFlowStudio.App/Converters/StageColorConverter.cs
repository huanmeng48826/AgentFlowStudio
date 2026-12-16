using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.App.Converters;

public sealed class StageStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush PendingBrush = new(Color.FromRgb(100, 116, 139));
    private static readonly SolidColorBrush RunningBrush = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush PassedBrush = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush FailedBrush = new(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush SkippedBrush = new(Color.FromRgb(71, 85, 105));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is StageStatus status
            ? status switch
            {
                StageStatus.Running => RunningBrush,
                StageStatus.Passed => PassedBrush,
                StageStatus.Failed => FailedBrush,
                StageStatus.Skipped => SkippedBrush,
                _ => PendingBrush
            }
            : PendingBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StageStatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is StageStatus status
            ? status switch
            {
                StageStatus.Running => "执行中",
                StageStatus.Passed => "已完成",
                StageStatus.Failed => "失败",
                StageStatus.Skipped => "已跳过",
                _ => "待执行"
            }
            : "待执行";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}
