namespace IfcXySwap.Core.Services;

/// <summary>
/// Сравнение координат. Вынесено отдельно, чтобы анализ и правка признавали
/// случай «X == Y» одинаково — иначе объект сменил бы статус после применения.
/// </summary>
internal static class CoordinateComparison
{
    private const double RelativeTolerance = 1e-9;

    /// <summary>Равны ли координаты с допуском, масштабируемым по величине значений.</summary>
    public static bool AreEqual(double first, double second) =>
        Math.Abs(first - second) <= RelativeTolerance * Math.Max(1d, Math.Max(Math.Abs(first), Math.Abs(second)));
}
