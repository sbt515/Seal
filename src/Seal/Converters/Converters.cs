using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Seal.Converters;

public sealed class PageVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class NullToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var has = value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true
        };
        var invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
        var show = invert ? !has : has;
        return show ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var show = value is true;
        if (string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase))
            show = !show;
        return show ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class SevBrushConverter : IValueConverter
{
    static readonly SolidColorBrush Good = Brush(0x3D, 0xDC, 0x97);
    static readonly SolidColorBrush Warn = Brush(0xE7, 0xB5, 0x49);
    static readonly SolidColorBrush Bad = Brush(0xF0, 0x71, 0x78);
    static readonly SolidColorBrush Info = Brush(0x6C, 0xB6, 0xFF);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string) switch
    {
        "good" => Good,
        "warn" => Warn,
        "bad" => Bad,
        _ => Info
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class StatusColorConverter : IValueConverter
{
    static readonly SolidColorBrush FgGood = Make(0xB8, 0xF5, 0xDE);
    static readonly SolidColorBrush BgGood = Make(0x14, 0x3D, 0x32);
    static readonly SolidColorBrush FgWarn = Make(0xFF, 0xE2, 0xA8);
    static readonly SolidColorBrush BgWarn = Make(0x3A, 0x2E, 0x14);
    static readonly SolidColorBrush FgBad = Make(0xFF, 0xC4, 0xC7);
    static readonly SolidColorBrush BgBad = Make(0x3A, 0x1C, 0x22);
    static readonly SolidColorBrush FgMuted = Make(0xC5, 0xD4, 0xE2);
    static readonly SolidColorBrush BgMuted = Make(0x1C, 0x28, 0x36);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var foreground = string.Equals(parameter as string, "fg", StringComparison.OrdinalIgnoreCase);
        return (value as string) switch
        {
            "Up" or "Online" or "Reachable" or "Gateway" => foreground ? FgGood : BgGood,
            "Local only" or "No cable" or "Stale" or "Probe" or "Delay" => foreground ? FgWarn : BgWarn,
            "No internet" or "Down" or "Unreachable" => foreground ? FgBad : BgBad,
            _ => foreground ? FgMuted : BgMuted
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    static SolidColorBrush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class KindBrushConverter : IValueConverter
{
    static readonly SolidColorBrush Hardware = Make(0x6C, 0xB6, 0xFF);
    static readonly SolidColorBrush Link = Make(0x3D, 0xDC, 0xB5);
    static readonly SolidColorBrush Internet = Make(0xE7, 0xB5, 0x49);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string) switch
    {
        "hardware" => Hardware,
        "internet" => Internet,
        _ => Link
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    static SolidColorBrush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class BarWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double width || values[1] is not double ratio)
            return 0d;
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0 || ratio <= 0)
            return 0d;
        return Math.Max(0, Math.Min(width, width * ratio));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
