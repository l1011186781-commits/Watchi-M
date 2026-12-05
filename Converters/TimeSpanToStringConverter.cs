using System.Globalization;
using System.Windows.Data;

namespace WatchiM.Converters;

/// <summary>
/// Formats TimeSpan values as mm:ss or h:mm:ss.
/// </summary>
public sealed class TimeSpanToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not TimeSpan ts || ts < TimeSpan.Zero)
            return "00:00";

        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"mm\:ss");
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => System.Windows.Data.Binding.DoNothing;
}