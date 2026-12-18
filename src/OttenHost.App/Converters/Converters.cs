using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using OttenHost.Core.Models;

namespace OttenHost.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var hasValue = value is not null && (!(value is string s) || !string.IsNullOrWhiteSpace(s));
        if (Invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var status = value is ServerStatus st ? st : ServerStatus.Offline;
        var hex = status switch
        {
            ServerStatus.Online => "#22C55E",
            ServerStatus.Starting => "#3B82F6",
            ServerStatus.Updating => "#F59E0B",
            ServerStatus.Stopping => "#F97316",
            ServerStatus.Error => "#EF4444",
            _ => "#64748B"
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is ServerStatus st ? st switch
        {
            ServerStatus.Online => "Online",
            ServerStatus.Starting => "Startet...",
            ServerStatus.Stopping => "Stoppt...",
            ServerStatus.Updating => "Update...",
            ServerStatus.Error => "Fehler",
            _ => "Offline"
        } : "Offline";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch
            {
                // fallback
            }
        }
        return new SolidColorBrush(Color.FromRgb(59, 130, 246));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BytesToReadableSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not long bytes)
            return "0 B";

        string[] units = ["B", "KB", "MB", "GB"];
        double len = bytes;
        var order = 0;
        while (len >= 1024 && order < units.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len:F1} {units[order]}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StringEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? parameter?.ToString() ?? string.Empty : Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => !(value is bool b && b);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => !(value is bool b && b);
}

public sealed class IntZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int i && i == 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class LogLineToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ErrorBrush = CreateFrozenBrush("#FCA5A5");
    private static readonly SolidColorBrush WarningBrush = CreateFrozenBrush("#FCD34D");
    private static readonly SolidColorBrush CommandBrush = CreateFrozenBrush("#60A5FA");
    private static readonly SolidColorBrush SystemBrush = CreateFrozenBrush("#C4B5FD");
    private static readonly SolidColorBrush InfoBrush = CreateFrozenBrush("#CBD5E1");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not LogLine line)
            return InfoBrush;

        if (line.Level == LogLevel.Error || line.Source == LogSource.Stderr)
            return ErrorBrush;
        if (line.Level == LogLevel.Warning)
            return WarningBrush;
        if (line.Level == LogLevel.Command || line.Source == LogSource.Rcon)
            return CommandBrush;
        if (line.Source is LogSource.System or LogSource.SteamCmd)
            return SystemBrush;

        return InfoBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
