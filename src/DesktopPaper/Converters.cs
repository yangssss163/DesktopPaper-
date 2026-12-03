using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace DesktopPaper;

public sealed class ImageSourceToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is ImageSource src)
        {
            var brush = new ImageBrush(src)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center,
            };
            return brush;
        }
        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hex = value as string;
        if (string.IsNullOrWhiteSpace(hex)) return new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x33));
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var cached)) return cached;
            SolidColorBrush brush;
            try
            {
                brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch
            {
                brush = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x33));
            }
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
