using IfcXySwap.Core.Models;
using Xbim.Common.Geometry;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Что именно будет записано в размещение объекта: новая точка вставки и оси,
/// плюс глобальный результат для показа в таблице.
/// </summary>
/// <param name="Location">Новая точка вставки в системе координат родителя.</param>
/// <param name="Axis">Новая ось Z (локальная).</param>
/// <param name="RefDirection">Новая ось X (локальная).</param>
/// <param name="GlobalLocation">Точка вставки после правки в глобальных координатах.</param>
/// <param name="GlobalCenter">Геометрический центр после правки.</param>
/// <param name="IsRightHanded">
/// Осталась ли тройка осей правой. Отражение (определитель −1) в <c>IfcAxis2Placement</c>
/// не записывается: там ось Y всегда выводится как Z × X.
/// </param>
public readonly record struct PlacementPlan(
    GlobalCoordinates Location,
    Direction3 Axis,
    Direction3 RefDirection,
    GlobalCoordinates GlobalLocation,
    GlobalCoordinates GlobalCenter,
    bool IsRightHanded)
{
    /// <summary>Ось Z совпадает со значением по умолчанию — её можно не записывать в файл.</summary>
    public bool AxisIsDefault => Axis.IsSameAs(Direction3.DefaultAxis);

    /// <summary>Ось X совпадает со значением по умолчанию.</summary>
    public bool RefDirectionIsDefault => RefDirection.IsSameAs(Direction3.DefaultRefDirection);
}

/// <summary>
/// Пересчёт размещения объекта под выбранный режим: <c>M' = M · A</c>, затем <c>L' = M' · P⁻¹</c>.
/// </summary>
/// <remarks>
/// Раздел 3.2 второго задания. Планировщик ничего не меняет в модели — им пользуются и
/// предпросмотр в таблице, и фактическая запись, поэтому показанные числа всегда совпадают
/// с записанными.
///
/// Запись строчная (row-vector): точка умножается на матрицу слева, <c>A * B</c> — «сначала A».
/// Поэтому полная матрица объекта собирается как <c>M = L · P</c>, а обратный переход —
/// <c>L' = M' · P⁻¹</c>.
/// </remarks>
public static class PlacementPlanner
{
    /// <summary>Ниже этого порога координаты и компоненты направлений обнуляются (раздел 3.3).</summary>
    private const double Epsilon = 1e-9;

    /// <summary>Знаков после запятой при округлении записываемых значений (раздел 3.3).</summary>
    private const int Digits = 9;

    /// <summary>
    /// План правки для объекта либо <c>null</c>, если данных не хватает
    /// (нет центра или не разобрано размещение).
    /// </summary>
    /// <param name="scope">
    /// Вокруг чего вращать объект: собственного центра или центра его группы.
    /// В режиме <see cref="TransformScope.Group"/> у всех объектов группы получается одна и
    /// та же матрица преобразования, поэтому их взаимное расположение не меняется.
    /// </param>
    public static PlacementPlan? Plan(
        ProxyPlacementInfo item,
        TransformMode mode,
        RotationDirection direction = RotationDirection.CounterClockwise,
        TransformScope scope = TransformScope.Group)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.Center is not { } center ||
            item.PivotCenter(scope) is not { } pivot ||
            item.PlacementMatrix is not { } placement ||
            item.ParentMatrix is not { } parent)
        {
            return null;
        }

        return Plan(center, placement, parent, mode, direction, pivot);
    }

    /// <summary>Тот же расчёт из готовых матриц — используется правкой и тестами.</summary>
    /// <param name="center">Геометрический центр самого объекта — его новое положение попадёт в отчёт.</param>
    /// <param name="pivot">
    /// Центр преобразования: для одиночного объекта совпадает с <paramref name="center"/>,
    /// для объекта в группе — центр всей группы.
    /// </param>
    public static PlacementPlan Plan(
        GlobalCoordinates center,
        XbimMatrix3D placement,
        XbimMatrix3D parent,
        TransformMode mode,
        RotationDirection direction = RotationDirection.CounterClockwise,
        GlobalCoordinates? pivot = null)
    {
        var transform = CenterTransform.BuildMatrix(pivot ?? center, mode, direction);

        var newPlacement = placement * transform;
        var newLocal = newPlacement * PlacementMath.InvertRigid(parent);

        // Строки матрицы — образы осей: первая X (RefDirection), третья Z (Axis).
        var refDirection = Normalize(new Direction3(newLocal.M11, newLocal.M12, newLocal.M13));
        var axis = Normalize(new Direction3(newLocal.M31, newLocal.M32, newLocal.M33));

        // Центр объекта двигается той же матрицей, что и размещение: у группы она построена
        // от общего центра, поэтому объект уезжает не «в свои» обменянные координаты.
        var movedCenter = CenterTransform.Apply(transform, center);

        return new PlacementPlan(
            Location: Round(new GlobalCoordinates(newLocal.OffsetX, newLocal.OffsetY, newLocal.OffsetZ)),
            Axis: Round(axis),
            RefDirection: Round(refDirection),
            GlobalLocation: Round(new GlobalCoordinates(newPlacement.OffsetX, newPlacement.OffsetY, newPlacement.OffsetZ)),
            GlobalCenter: Round(movedCenter),
            IsRightHanded: Determinant(newLocal) > 0);
    }

    /// <summary>Определитель поворотной части матрицы: положительный — тройка осей правая.</summary>
    public static double Determinant(XbimMatrix3D matrix) =>
        matrix.M11 * (matrix.M22 * matrix.M33 - matrix.M23 * matrix.M32)
        - matrix.M12 * (matrix.M21 * matrix.M33 - matrix.M23 * matrix.M31)
        + matrix.M13 * (matrix.M21 * matrix.M32 - matrix.M22 * matrix.M31);

    private static Direction3 Normalize(Direction3 direction)
    {
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        return length < Epsilon ? direction : new Direction3(direction.X / length, direction.Y / length, direction.Z / length);
    }

    /// <summary>
    /// Округление по разделу 3.3: иначе в файл уедут значения вида
    /// <c>(6.12303176911189E-17, 1., 0.)</c> вместо <c>(0., 1., 0.)</c>.
    /// </summary>
    private static GlobalCoordinates Round(GlobalCoordinates value) =>
        new(Round(value.X), Round(value.Y), Round(value.Z));

    private static Direction3 Round(Direction3 value) =>
        new(Round(value.X), Round(value.Y), Round(value.Z));

    private static double Round(double value)
    {
        var rounded = Math.Round(value, Digits, MidpointRounding.AwayFromZero);
        return Math.Abs(rounded) < Epsilon ? 0d : rounded;
    }
}
