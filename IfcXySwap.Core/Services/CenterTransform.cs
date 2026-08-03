using IfcXySwap.Core.Models;
using Xbim.Common.Geometry;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Глобальное преобразование объекта для каждого режима из раздела 4 второго задания.
/// </summary>
/// <remarks>
/// Запись строчная (row-vector), как во всём остальном коде: точка умножается на матрицу слева,
/// а произведение <c>A * B</c> означает «сначала A, затем B».
///
/// Новый центр объекта считается не отдельной формулой, а применением той же матрицы к центру —
/// иначе предпросмотр в таблице и фактическая правка на этапе 3 могли бы разойтись.
/// </remarks>
public static class CenterTransform
{
    /// <summary>Новый центр объекта после преобразования вокруг собственного центра.</summary>
    public static GlobalCoordinates Apply(
        GlobalCoordinates center,
        TransformMode mode,
        RotationDirection direction = RotationDirection.CounterClockwise) =>
        Apply(BuildMatrix(center, mode, direction), center);

    /// <summary>
    /// Новое положение точки под уже построенной матрицей.
    /// </summary>
    /// <remarks>
    /// Нужно для групп: матрица там строится от общего центра группы, а двигать ею приходится
    /// центр каждого объекта по отдельности. Считать новый центр объекта отдельной формулой
    /// нельзя — предпросмотр разошёлся бы с правкой.
    /// </remarks>
    public static GlobalCoordinates Apply(XbimMatrix3D matrix, GlobalCoordinates point)
    {
        var moved = matrix.Transform(new XbimPoint3D(point.X, point.Y, point.Z));
        return new GlobalCoordinates(moved.X, moved.Y, moved.Z);
    }

    /// <summary>
    /// Матрица глобального преобразования объекта с центром <paramref name="center"/>.
    /// На этапе 3 ею же будет пересчитываться полная матрица размещения: <c>M' = M · A</c>.
    /// </summary>
    public static XbimMatrix3D BuildMatrix(
        GlobalCoordinates center,
        TransformMode mode,
        RotationDirection direction = RotationDirection.CounterClockwise) => mode switch
    {
        // Повернуть вокруг собственного центра, затем перенести центр в точку с обменянными X и Y.
        TransformMode.SwapCentersRotateShape =>
            XbimMatrix3D.CreateTranslation(-center.X, -center.Y, -center.Z)
            * Rotation(direction)
            * XbimMatrix3D.CreateTranslation(center.Y, center.X, center.Z),

        TransformMode.MirrorDiagonal => MirrorDiagonal,

        TransformMode.RotateAboutOrigin => Rotation(direction),

        _ => XbimMatrix3D.Identity,
    };

    /// <summary>Поворот на 90° вокруг оси Z. Строки матрицы — образы осей X, Y, Z.</summary>
    private static XbimMatrix3D Rotation(RotationDirection direction) =>
        direction == RotationDirection.CounterClockwise
            ? new XbimMatrix3D(
                0, 1, 0, 0,
                -1, 0, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1)
            : new XbimMatrix3D(
                0, -1, 0, 0,
                1, 0, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1);

    /// <summary>Отражение относительно диагонали: (x, y, z) → (y, x, z).</summary>
    private static XbimMatrix3D MirrorDiagonal => new(
        0, 1, 0, 0,
        1, 0, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1);
}
