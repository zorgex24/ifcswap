namespace IfcXySwap.Core.Models;

/// <summary>
/// Группа объектов, обрабатываемая как одно целое: соприкасающиеся (или перекрывающиеся)
/// <c>IfcBuildingElementProxy</c> вместе с общим габаритом и центром.
/// </summary>
/// <remarks>
/// Пример из <c>Docs/Sample2.ifc</c>: 12 отрезков трубы стоят встык по три, образуя четыре
/// линии. Поворот каждого отрезка вокруг собственного центра развалил бы линию — поэтому
/// вся группа поворачивается вокруг <see cref="Center"/> как одно тело.
/// </remarks>
public sealed class ProxyGroupInfo
{
    /// <summary>Порядковый номер группы в отчёте, начиная с 1.</summary>
    public int Index { get; init; }

    /// <summary>Номера сущностей объектов группы.</summary>
    public IReadOnlyList<int> MemberLabels { get; init; } = Array.Empty<int>();

    /// <summary>Общий габарит группы в глобальных координатах.</summary>
    public Bounds3D Bounds { get; init; }

    /// <summary>Число объектов в группе.</summary>
    public int Size => MemberLabels.Count;

    /// <summary>
    /// Геометрический центр группы — центр общего габарита. Вокруг него поворачивается
    /// вся группа, и именно он переносится в точку с обменянными X и Y.
    /// </summary>
    public GlobalCoordinates Center => Bounds.Center;

    /// <summary>Группа состоит из единственного объекта — правка равна поэлементной.</summary>
    public bool IsSingle => MemberLabels.Count <= 1;
}
