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
    /// Глобальные координаты точки, заданной в локальной системе размещения <paramref name="parentChain"/>.
    /// </summary>
    public static GlobalCoordinates ToGlobal(XbimMatrix3D parentChain, double x, double y, double z)
    {
        var point = parentChain.Transform(new XbimPoint3D(x, y, z));
        return new GlobalCoordinates(point.X, point.Y, point.Z);
    }

    /// <summary>
    /// Матрица одного звена — <c>IfcAxis2Placement2D</c> или <c>IfcAxis2Placement3D</c>.
    /// Используется готовое расширение из Xbim.Essentials (проверено: присутствует в 6.1.605),
    /// вызывается явно, чтобы не спорить с одноимёнными расширениями из пространства имён <c>Xbim.Ifc</c>.
    /// </summary>
    private static XbimMatrix3D ToMatrix(IIfcAxis2Placement? axisPlacement) => axisPlacement switch
    {
        IIfcAxis2Placement3D placement3D => XbimPlacementExtensions.ToMatrix3D(placement3D),
        IIfcAxis2Placement2D placement2D => XbimPlacementExtensions.ToMatrix3D(placement2D),
        _ => XbimMatrix3D.Identity,
    };
}
