using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PS4PkgUpdater;

/// <summary>Visible when the value is true / non-null / non-empty. Pass "invert" as parameter to flip.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            _ => true,
        };
        if (parameter is "invert") visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is long l ? Core.Format.Bytes(l) : "-";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Colour of the status dot (Idle, Ready, Busy, Done, Warning, Error).</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    private static readonly System.Windows.Media.Brush Idle = Freeze("#8A93B5"), Ready = Freeze("#4F7BFF"),
        Busy = Freeze("#FFA726"), Done = Freeze("#2FD47A"), Warning = Freeze("#FFB547"), Error = Freeze("#FF5A6A");

    private static System.Windows.Media.Brush Freeze(string c)
    {
        var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c));
        b.Freeze();
        return b;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ViewModels.StatusKind.Ready => Ready,
        ViewModels.StatusKind.Busy => Busy,
        ViewModels.StatusKind.Done => Done,
        ViewModels.StatusKind.Warning => Warning,
        ViewModels.StatusKind.Error => Error,
        _ => Idle,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>▾ when collapsed, ▴ when expanded.</summary>
public sealed class ChevronConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? "▴" : "▾";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
