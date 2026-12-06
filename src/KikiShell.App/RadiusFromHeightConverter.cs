using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows;

namespace KikiShell.App;

// Радиус скругления = половина высоты: подложка всегда пилюля при любой ширине.
public sealed class RadiusFromHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var height = value is double d ? d : 0.0;
        return new CornerRadius(Math.Max(0, height) / 2);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
