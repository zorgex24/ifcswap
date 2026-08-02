using IfcXySwap.Core.Models;
using Xbim.Common.Geometry;
using Xbim.Ifc4.Interfaces;
using XbimPlacementExtensions = Xbim.Ifc.Extensions.IfcPlacementExtensions;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Пересчёт локальных координат точки вставки в глобальные —
/// накопленным произведением матриц по цепочке <c>PlacementRelTo</c>.
/// </summary>
/// <remarks>
/// xBIM использует строчную (row-vector) запись: точка умножается на матрицу слева,
/// поэтому цепочка «ребёнок → родитель» собирается как <c>M_child * M_parent * … * M_root</c>.
/// Проверяется тестом <c>PlacementMathTests</c> — сравнением с готовым
/// <c>IfcPlacementExtensions.ToMatrix3D(IIfcObjectPlacement)</c> из установленной версии Xbim.Essentials.
/// </remarks>
internal static class PlacementMath
{
    /// <summary>
    /// Ограничение глубины на случай зацикленной цепочки <c>PlacementRelTo</c> в битом файле.
    /// </summary>
    private const int MaxChainDepth = 512;

    /// <summary>
    /// Матрица родительской цепочки: произведение матриц всех размещений выше данного.
    /// Для размещения в корне модели возвращает единичную матрицу.
    /// </summary>
    /// <remarks>
    /// Умножив на неё локальную точку вставки, получаем глобальные координаты объекта —
    /// как до обмена, так и после (достаточно подставить (Y, X, Z)).
    /// </remarks>
    public static XbimMatrix3D GetParentChainMatrix(IIfcObjectPlacement? placement)
    {
        if (placement is not IIfcLocalPlacement local)
            return XbimMatrix3D.Identity;

        return GetChainMatrix(local.PlacementRelTo);
    }

    /// <summary>
    /// Полная матрица размещения: собственная матрица плюс вся родительская цепочка.
    /// </summary>
    public static XbimMatrix3D GetChainMatrix(IIfcObjectPlacement? placement)
    {
        var result = XbimMatrix3D.Identity;
        var visited = new HashSet<int>();
        var current = placement;
        var depth = 0;

        while (current is not null && depth++ < MaxChainDepth)
        {
            if (!visited.Add(current.EntityLabel))
                break; // цикл в PlacementRelTo — дальше не идём

            if (current is not IIfcLocalPlacement local)
                break; // IfcGridPlacement и прочее в цепочке не разбираем

            result *= ToMatrix(local.RelativePlacement);
            current = local.PlacementRelTo;
        }

        return result;
    }

    /// <summary>
    /// Обращение матрицы жёсткого движения: поворот транспонируется, перенос берётся со знаком минус.
    /// </summary>
    /// <remarks>
    /// Размещения IFC не содержат масштаба — <c>IfcAxis2Placement3D</c> по стандарту ортонормирован,
    /// поэтому обращать общий случай незачем. Собственный расчёт вместо <c>XbimMatrix3D.Invert</c>
    /// выбран сознательно: он не зависит от поведения библиотеки на вырожденных матрицах
    /// и явно фиксирует допущение о жёстком движении.
    /// </remarks>
    public static XbimMatrix3D InvertRigid(XbimMatrix3D matrix)
    {
        // Строчная запись: строки 1–3 — оси, четвёртая — перенос.
        var offsetX = -(matrix.OffsetX * matrix.M11 + matrix.OffsetY * matrix.M12 + matrix.OffsetZ * matrix.M13);
        var offsetY = -(matrix.OffsetX * matrix.M21 + matrix.OffsetY * matrix.M22 + matrix.OffsetZ * matrix.M23);
        var offsetZ = -(matrix.OffsetX * matrix.M31 + matrix.OffsetY * matrix.M32 + matrix.OffsetZ * matrix.M33);

        return new XbimMatrix3D(
            matrix.M11, matrix.M21, matrix.M31, 0,
            matrix.M12, matrix.M22, matrix.M32, 0,
            matrix.M13, matrix.M23, matrix.M33, 0,
            offsetX, offsetY, offsetZ, 1);
    }

    /// <summary>
    /// Глобальные координаты точки, заданной в локальной системе размещения <paramref name="parentChain"/>.
    /// </summary>
    public static GlobalCoordinates ToGlobal(XbimMatrix3D parentChain, double x, double y, double z)
    {
        var point = parentChain.Transform(new XbimPoint3D(x, y, z));
        return new GlobalCoordinates(point.X, point.Y, point.Z);
    }

    /// <summary>
    /// Матрица одного звена — <c>IfcAxis2Placement2D</c> или <c>IfcAxis2Placement3D</c>.
    /// </summary>
    /// <remarks>
    /// Матрица собирается своими руками по ISO 10303-42, а не берётся из
    /// <c>IfcPlacementExtensions.ToMatrix3D</c>. Причина — два проверенных дефекта
    /// Xbim.Essentials 6.1.605:
    /// <list type="bullet">
    /// <item>для <c>IfcAxis2Placement3D</c> с заданным <c>RefDirection</c>, но без <c>Axis</c>,
    /// возвращается единичный поворот — то есть поворот объекта просто теряется,
    /// хотя по стандарту <c>Axis</c> по умолчанию равен (0,0,1);</item>
    /// <item>для <c>IfcAxis2Placement2D</c> без <c>RefDirection</c> в перенос по Z попадает NaN:
    /// у двумерной точки нет третьей координаты.</item>
    /// </list>
    /// Оба случая встречаются в реальных файлах и оба тихо портят результат правки.
    /// </remarks>
    public static XbimMatrix3D ToMatrix(IIfcAxis2Placement? axisPlacement) => axisPlacement switch
    {
        IIfcAxis2Placement3D placement3D => Matrix3D(placement3D),
        IIfcAxis2Placement2D placement2D => Matrix2D(placement2D),
        _ => XbimMatrix3D.Identity,
    };

    private static XbimMatrix3D Matrix3D(IIfcAxis2Placement3D placement)
    {
        var z = Normalize(Ratios(placement.Axis) ?? [0, 0, 1], [0d, 0d, 1d]);
        var reference = Ratios(placement.RefDirection) ?? [1, 0, 0];

        // Ортогонализация X относительно Z: в файлах они не обязаны быть строго перпендикулярны.
        var projection = Dot(reference, z);
        var x = Normalize(
            [
                reference[0] - projection * z[0],
                reference[1] - projection * z[1],
                reference[2] - projection * z[2],
            ],
            fallback: Perpendicular(z));

        var y = Cross(z, x);
        var location = Coordinates(placement.Location);

        return new XbimMatrix3D(
            x[0], x[1], x[2], 0,
            y[0], y[1], y[2], 0,
            z[0], z[1], z[2], 0,
            location[0], location[1], location[2], 1);
    }

    private static XbimMatrix3D Matrix2D(IIfcAxis2Placement2D placement)
    {
        var reference = Ratios(placement.RefDirection) ?? [1, 0, 0];
        var x = Normalize([reference[0], reference.Length > 1 ? reference[1] : 0d, 0d], [1d, 0d, 0d]);
        var location = Coordinates(placement.Location);

        // Двумерное размещение лежит в плоскости XY: Z всегда ноль, а не «нет координаты».
        return new XbimMatrix3D(
            x[0], x[1], 0, 0,
            -x[1], x[0], 0, 0,
            0, 0, 1, 0,
            location[0], location[1], 0, 1);
    }

    private static double[] Coordinates(IIfcCartesianPoint? point)
    {
        if (point is null)
            return [0d, 0d, 0d];

        var count = point.Coordinates.Count;
        return
        [
            count > 0 ? (double)point.X : 0d,
            count > 1 ? (double)point.Y : 0d,
            count > 2 ? (double)point.Z : 0d,
        ];
    }

    private static double[]? Ratios(IIfcDirection? direction)
    {
        if (direction is null)
            return null;

        var values = direction.DirectionRatios.Select(r => (double)r).ToArray();
        if (values.Length == 0)
            return null;

        return [values[0], values.Length > 1 ? values[1] : 0d, values.Length > 2 ? values[2] : 0d];
    }

    private static double[] Normalize(double[] vector, double[] fallback)
    {
        var length = Math.Sqrt(Dot(vector, vector));
        return length < 1e-12 ? fallback : [vector[0] / length, vector[1] / length, vector[2] / length];
    }

    private static double Dot(double[] first, double[] second) =>
        first[0] * second[0] + first[1] * second[1] + first[2] * second[2];

    private static double[] Cross(double[] first, double[] second) =>
    [
        first[1] * second[2] - first[2] * second[1],
        first[2] * second[0] - first[0] * second[2],
        first[0] * second[1] - first[1] * second[0],
    ];

    /// <summary>Любой единичный вектор, перпендикулярный данному, — на случай вырожденного RefDirection.</summary>
    private static double[] Perpendicular(double[] axis)
    {
        var candidate = Math.Abs(axis[0]) < 0.9 ? new[] { 1d, 0d, 0d } : [0d, 1d, 0d];
        var projection = Dot(candidate, axis);
        return Normalize(
            [
                candidate[0] - projection * axis[0],
                candidate[1] - projection * axis[1],
                candidate[2] - projection * axis[2],
            ],
            [1d, 0d, 0d]);
    }
}
