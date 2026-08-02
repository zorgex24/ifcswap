using System.Globalization;
using System.Windows.Data;
using IfcXySwap.Core.Models;

namespace IfcXySwap.App.Converters;

/// <summary>
/// Человекочитаемое название режима преобразования и направления поворота —
/// названия живут в Core рядом с самими перечислениями, а не дублируются в разметке.
/// </summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        TransformMode mode => mode.ToDisplayString(),
        RotationDirection direction => direction.ToDisplayString(),
        _ => value?.ToString() ?? string.Empty,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
