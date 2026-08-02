namespace IfcXySwap.Core.Models;

/// <summary>
/// Геометрия одного <c>IfcBuildingElementProxy</c>: представления, габарит и центр.
/// Заполняется <c>ProxyGeometryIndex</c> один раз на файл.
/// </summary>
public sealed class ProxyGeometryInfo
{
    /// <summary>Номер сущности объекта.</summary>
    public int EntityLabel { get; init; }

    /// <summary>У объекта есть хотя бы одно представление.</summary>
    public bool HasRepresentation { get; init; }

    /// <summary>Все представления объекта с типами элементов.</summary>
    public IReadOnlyList<RepresentationInfo> Representations { get; init; } = Array.Empty<RepresentationInfo>();

    /// <summary>Габарит геометрии в локальной системе координат объекта.</summary>
    public Bounds3D? LocalBounds { get; init; }

    /// <summary>Откуда взят габарит.</summary>
    public BoundsSource Source { get; init; }

    /// <summary>Точность габарита.</summary>
    public BoundsAccuracy Accuracy { get; init; } = BoundsAccuracy.Exact;

    /// <summary>Типы элементов геометрии, которые обход не разобрал.</summary>
    public IReadOnlyDictionary<string, int> UnsupportedTypes { get; init; } = new Dictionary<string, int>();

    /// <summary>Ссылки объекта на общие карты представления.</summary>
    public IReadOnlyList<MappedItemInfo> MappedItems { get; init; } = Array.Empty<MappedItemInfo>();

    /// <summary>Пояснения по геометрии объекта.</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Центр локального габарита. Локальный ноль объекта — это и есть его точка вставки,
    /// поэтому та же величина показывает смещение центра геометрии от точки вставки.
    /// </summary>
    public GlobalCoordinates? LocalCenter => LocalBounds?.Center;

    /// <summary>Расстояние от точки вставки до центра геометрии.</summary>
    public double? CenterOffset
    {
        get
        {
            if (LocalCenter is not { } center)
                return null;
            return Math.Sqrt(center.X * center.X + center.Y * center.Y + center.Z * center.Z);
        }
    }

    /// <summary>
    /// Центр геометрии в глобальных координатах — локальный центр, проведённый через всю
    /// цепочку <c>PlacementRelTo</c>. Именно он преобразуется на этапе правки.
    /// </summary>
    public GlobalCoordinates? GlobalCenter { get; set; }
}
