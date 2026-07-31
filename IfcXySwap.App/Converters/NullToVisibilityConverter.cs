using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace IfcXySwap.App.Converters;

/// <summary>
/// Показывает элемент, только если значение задано и не является пустой строкой.
/// </summary>
[ValueConversion(typeof(object), typeof(Visibility))]
public sealed class NullToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null && (value is not string text || !string.IsNullOrWhiteSpace(text));
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("Обратное преобразование не требуется.");
}
