using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenBullet2.Native.Converters;

// From https://stackoverflow.com/a/5182660/4332314
public class BooleanConverter<T> : IValueConverter
{
    public BooleanConverter(T trueValue, T falseValue)
    {
        True = trueValue;
        False = falseValue;
    }

    public T True { get; set; }
    public T False { get; set; }

    public virtual object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? True : False;

    public virtual object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is T convertedValue && EqualityComparer<T>.Default.Equals(convertedValue, True);
}

public sealed class BoolToVisibilityConverter : BooleanConverter<Visibility>
{
    public BoolToVisibilityConverter() :
        base(Visibility.Visible, Visibility.Collapsed)
    {

    }
}

public sealed class BoolToThicknessConverter : BooleanConverter<Thickness>
{
    public BoolToThicknessConverter() :
        base(new Thickness(1), new Thickness(0))
    {

    }
}

public sealed class BoolToTextWrappingConverter : BooleanConverter<TextWrapping>
{
    public BoolToTextWrappingConverter() :
        base(TextWrapping.Wrap, TextWrapping.NoWrap)
    {

    }
}

// Red border brush when true (invalid input), transparent otherwise, so the
// border thickness can stay constant and the layout does not shift.
public sealed class BoolToErrorBrushConverter : BooleanConverter<Brush>
{
    public BoolToErrorBrushConverter() :
        base(new SolidColorBrush(Color.FromRgb(0xFF, 0x63, 0x47)), Brushes.Transparent)
    {

    }
}
