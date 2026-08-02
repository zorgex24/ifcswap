using Xbim.Common.Step21;

namespace IfcXySwap.Core.Models;

/// <summary>Осепараллельный габаритный параллелепипед (AABB).</summary>
public readonly record struct Bounds3D(
    double MinX, double MinY, double MinZ,
    double MaxX, double MaxY, double MaxZ)
{
    /// <summary>Центр габарита.</summary>
    public GlobalCoordinates Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2, (MinZ + MaxZ) / 2);

    /// <summary>Размер по осям.</summary>
    public GlobalCoordinates Size => new(MaxX - MinX, MaxY - MinY, MaxZ - MinZ);

    /// <summary>Длина диагонали — мера «величины» объекта.</summary>
    public double Diagonal
    {
        get
        {
            var size = Size;
            return Math.Sqrt(size.X * size.X + size.Y * size.Y + size.Z * size.Z);
        }
    }
}

/// <summary>Откуда взят габарит объекта.</summary>
public enum BoundsSource
{
    /// <summary>Габарит не удалось получить.</summary>
    None,

    /// <summary>Представление с <c>RepresentationIdentifier = "Body"</c> — основной случай.</summary>
    Body,

    /// <summary>Готовый <c>IfcBoundingBox</c> — самый дешёвый и точный путь.</summary>
    BoundingBox,

    /// <summary>Представления "Body" нет, взято первое доступное.</summary>
    FirstAvailable,
}

/// <summary>Насколько габарит соответствует реальной форме.</summary>
public enum BoundsAccuracy
{
    /// <summary>Габарит собран по фактическим точкам геометрии.</summary>
    Exact,

    /// <summary>Часть элементов огрублена (тела вращения, булевы операции, преобразования карт).</summary>
    Approximate,
}

/// <summary>В какой системе координат фактически задана геометрия объекта.</summary>
public enum GeometryFrame
{
    /// <summary>Определить не удалось — нет геометрии или нет размещения.</summary>
    Unknown,

    /// <summary>Геометрия вокруг локального нуля: положение объекта несёт размещение.</summary>
    LocalCoordinates,

    /// <summary>Точка вставки нулевая, а точки представления содержат абсолютные координаты.</summary>
    WorldCoordinates,

    /// <summary>Геометрии нет вовсе.</summary>
    NoGeometry,
}

/// <summary>Одно представление объекта и типы его элементов.</summary>
/// <param name="Identifier"><c>RepresentationIdentifier</c>: Body / Axis / FootPrint / …</param>
/// <param name="Type"><c>RepresentationType</c>: Brep / SweptSolid / Tessellation / MappedRepresentation / …</param>
/// <param name="ItemTypes">Типы элементов <c>Items</c> с количеством вхождений.</param>
public readonly record struct RepresentationInfo(
    string Identifier,
    string Type,
    IReadOnlyDictionary<string, int> ItemTypes);

/// <summary>Ссылка объекта на общую карту представления.</summary>
/// <param name="RepresentationMapLabel">Номер <c>IfcRepresentationMap</c>.</param>
/// <param name="UsersInModel">Сколько <c>IfcMappedItem</c> модели ссылается на эту карту.</param>
public readonly record struct MappedItemInfo(int RepresentationMapLabel, int UsersInModel);

/// <summary>Одно звено цепочки <c>PlacementRelTo</c>.</summary>
/// <param name="PlacementLabel">Номер сущности размещения.</param>
/// <param name="PlacementType">Тип размещения.</param>
/// <param name="OwnerType">Тип продукта, которому принадлежит размещение (площадка, здание, этаж), либо <c>null</c>.</param>
/// <param name="OwnerName">Имя этого продукта, если задано.</param>
public readonly record struct PlacementChainLink(
    int PlacementLabel,
    string PlacementType,
    string? OwnerType,
    string? OwnerName);

/// <summary>Структура одного <c>IfcBuildingElementProxy</c> — результат диагностики без единой правки.</summary>
public sealed class ProxyStructureInfo
{
    /// <summary>Порядковый номер, начиная с 1.</summary>
    public int Index { get; init; }

    /// <summary>Номер сущности в файле.</summary>
    public int EntityLabel { get; init; }

    /// <summary>GlobalId объекта.</summary>
    public string GlobalId { get; init; } = string.Empty;

    /// <summary>Имя объекта.</summary>
    public string? Name { get; init; }

    /// <summary>Фактический IFC-тип.</summary>
    public string IfcType { get; init; } = string.Empty;

    /// <summary>Тип <c>ObjectPlacement</c> либо «отсутствует».</summary>
    public string PlacementType { get; set; } = "отсутствует";

    /// <summary>Номер сущности <c>ObjectPlacement</c>, если оно есть.</summary>
    public int? PlacementLabel { get; set; }

    /// <summary>Цепочка <c>PlacementRelTo</c> от объекта к корню.</summary>
    public IReadOnlyList<PlacementChainLink> ParentChain { get; set; } = Array.Empty<PlacementChainLink>();

    /// <summary>Глубина цепочки <c>PlacementRelTo</c> (0 — размещение в корне модели).</summary>
    public int ChainDepth => ParentChain.Count;

    /// <summary>Тип <c>RelativePlacement</c> либо <c>null</c>.</summary>
    public string? RelativePlacementType { get; set; }

    /// <summary>Координаты точки вставки, как они записаны в файле.</summary>
    public IReadOnlyList<double>? LocationCoordinates { get; set; }

    /// <summary>Номер сущности точки вставки.</summary>
    public int? LocationLabel { get; set; }

    /// <summary>Ось Z размещения; <c>null</c> — в файле не задана (действует значение по умолчанию).</summary>
    public IReadOnlyList<double>? Axis { get; set; }

    /// <summary>Ось X размещения; <c>null</c> — в файле не задана.</summary>
    public IReadOnlyList<double>? RefDirection { get; set; }

    /// <summary>Все представления объекта с типами элементов.</summary>
    public IReadOnlyList<RepresentationInfo> Representations { get; set; } = Array.Empty<RepresentationInfo>();

    /// <summary>Габарит геометрии в локальной системе координат объекта.</summary>
    public Bounds3D? LocalBounds { get; set; }

    /// <summary>Откуда взят габарит.</summary>
    public BoundsSource BoundsSource { get; set; }

    /// <summary>Точность габарита.</summary>
    public BoundsAccuracy BoundsAccuracy { get; set; } = BoundsAccuracy.Exact;

    /// <summary>
    /// Центр локального габарита. Локальный ноль объекта — это и есть его точка вставки,
    /// поэтому эта же величина показывает смещение центра геометрии от точки вставки.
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

    /// <summary>Центр геометрии в глобальных координатах — с учётом всей цепочки размещений.</summary>
    public GlobalCoordinates? GlobalCenter { get; set; }

    /// <summary>Ссылки объекта на общие карты представления.</summary>
    public IReadOnlyList<MappedItemInfo> MappedItems { get; set; } = Array.Empty<MappedItemInfo>();

    /// <summary>Типы элементов геометрии, которые сборщик габаритов не разобрал.</summary>
    public IReadOnlyDictionary<string, int> UnsupportedGeometryTypes { get; set; } =
        new Dictionary<string, int>();

    /// <summary>В какой системе координат фактически задана геометрия.</summary>
    public GeometryFrame Frame { get; set; } = GeometryFrame.Unknown;

    /// <summary>Пояснения по объекту.</summary>
    public IReadOnlyList<string> Notes { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Отчёт диагностики: что за структура у файла и можно ли вообще добиться результата правкой размещений.
/// Строится до любой правки и ничего в модели не меняет.
/// </summary>
public sealed class StructureProbeReport
{
    /// <summary>Путь к исходному файлу.</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>Схема модели.</summary>
    public XbimSchemaVersion Schema { get; init; }

    /// <summary>Всего сущностей в модели.</summary>
    public int TotalEntities { get; init; }

    /// <summary>Найдено прокси (включая наследников).</summary>
    public int ProxiesFound { get; init; }

    /// <summary>Сколько объектов разобрано подробно (ограничение задаётся вызывающим).</summary>
    public int DetailLimit { get; init; }

    /// <summary>Подробные карточки объектов — первые <see cref="DetailLimit"/> штук.</summary>
    public IReadOnlyList<ProxyStructureInfo> Items { get; init; } = Array.Empty<ProxyStructureInfo>();

    /// <summary>Типы <c>ObjectPlacement</c> по всем объектам.</summary>
    public IReadOnlyDictionary<string, int> PlacementTypes { get; init; } = new Dictionary<string, int>();

    /// <summary>Глубина цепочки <c>PlacementRelTo</c> по всем объектам.</summary>
    public IReadOnlyDictionary<int, int> ChainDepths { get; init; } = new Dictionary<int, int>();

    /// <summary>Пары «RepresentationIdentifier / RepresentationType» по всем объектам.</summary>
    public IReadOnlyDictionary<string, int> RepresentationTypes { get; init; } = new Dictionary<string, int>();

    /// <summary>Типы элементов геометрии по всем объектам.</summary>
    public IReadOnlyDictionary<string, int> GeometryItemTypes { get; init; } = new Dictionary<string, int>();

    /// <summary>Типы геометрии, которые сборщик габаритов не разобрал, с числом вхождений.</summary>
    public IReadOnlyDictionary<string, int> UnsupportedGeometryTypes { get; init; } = new Dictionary<string, int>();

    /// <summary>У скольких объектов ось Z задана в файле явно.</summary>
    public int AxisExplicit { get; init; }

    /// <summary>У скольких объектов ось X задана в файле явно.</summary>
    public int RefDirectionExplicit { get; init; }

    /// <summary>Сколько объектов ссылается на общие <c>IfcRepresentationMap</c>.</summary>
    public int ObjectsWithMappedItems { get; init; }

    /// <summary>Распределение объектов по системе координат геометрии.</summary>
    public IReadOnlyDictionary<GeometryFrame, int> Frames { get; init; } = new Dictionary<GeometryFrame, int>();

    /// <summary>Объектов с геометрией в мировых координатах.</summary>
    public int WorldCoordinateObjects => Frames.TryGetValue(GeometryFrame.WorldCoordinates, out var count) ? count : 0;

    /// <summary>Объектов с геометрией вокруг локального нуля.</summary>
    public int LocalCoordinateObjects => Frames.TryGetValue(GeometryFrame.LocalCoordinates, out var count) ? count : 0;

    /// <summary>Объектов без геометрии.</summary>
    public int NoGeometryObjects => Frames.TryGetValue(GeometryFrame.NoGeometry, out var count) ? count : 0;

    /// <summary>Итоговый вывод по файлу.</summary>
    public GeometryFrame Verdict
    {
        get
        {
            if (ProxiesFound == 0)
                return GeometryFrame.Unknown;
            if (WorldCoordinateObjects > 0 && WorldCoordinateObjects >= LocalCoordinateObjects)
                return GeometryFrame.WorldCoordinates;
            if (LocalCoordinateObjects > 0)
                return GeometryFrame.LocalCoordinates;
            if (NoGeometryObjects == ProxiesFound)
                return GeometryFrame.NoGeometry;
            return GeometryFrame.Unknown;
        }
    }

    /// <summary>Вывод одной строкой — для панели сводки главного окна.</summary>
    public string VerdictLine => Verdict switch
    {
        GeometryFrame.WorldCoordinates =>
            $"Геометрия задана в мировых координатах ({WorldCoordinateObjects} из {ProxiesFound}): " +
            "точка вставки нулевая, координаты лежат в точках представления. " +
            "Правка размещения объект всё равно переместит — она действует на всю его геометрию, — " +
            "но точка вставки после неё окажется далеко от самой геометрии.",
        GeometryFrame.LocalCoordinates =>
            $"Геометрия задана в локальных координатах объекта ({LocalCoordinateObjects} из {ProxiesFound}): " +
            "положение объекта несёт размещение — правка размещения даст результат.",
        GeometryFrame.NoGeometry =>
            "Ни у одного объекта нет представления — габариты и центры посчитать не по чему.",
        _ => "Определить систему координат геометрии не удалось.",
    };
}
