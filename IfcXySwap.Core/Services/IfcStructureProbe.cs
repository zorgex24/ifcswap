using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Диагностика структуры файла: как заданы размещения прокси и где на самом деле лежат
/// координаты объектов — в размещении или в точках представления.
/// </summary>
/// <remarks>
/// Модель только читается. Ответ на главный вопрос («правка размещения вообще что-нибудь
/// изменит?») даёт <see cref="StructureProbeReport.Verdict"/>: если геометрия задана
/// в мировых координатах при нулевой точке вставки, править размещение бессмысленно.
/// </remarks>
public sealed class IfcStructureProbe
{
    /// <summary>Сколько объектов разбирается подробно, если вызывающий не указал иное.</summary>
    public const int DefaultDetailLimit = 20;

    /// <summary>
    /// Габарит считается «далёким от локального нуля», если центр отстоит от него больше,
    /// чем на десять собственных диагоналей объекта и больше метра.
    /// Смещённая геометрия (центр в паре метров от точки вставки) под правило не подпадает —
    /// это нормальный локальный случай, а не мировые координаты.
    /// </summary>
    private const double FarFromOriginFactor = 10d;

    private const double MinimumFarDistance = 1d;

    /// <summary>Точка вставки считается нулевой при отклонении меньше этого значения.</summary>
    private const double ZeroTolerance = 1e-9;

    /// <summary>
    /// Собрать отчёт по модели. Ничего не изменяет.
    /// </summary>
    /// <param name="geometry">
    /// Готовый индекс габаритов. Если не передан — строится здесь же; при открытии файла
    /// он уже посчитан для таблицы центров, и обходить представления второй раз незачем.
    /// </param>
    public StructureProbeReport Probe(
        IModel model,
        string sourcePath = "",
        int detailLimit = DefaultDetailLimit,
        ProxyGeometryIndex? geometry = null,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        geometry ??= ProxyGeometryIndex.Build(model, progress, cancellationToken);

        var proxies = model.Instances.OfType<IIfcBuildingElementProxy>().ToList();
        var placementOwners = BuildPlacementOwnerIndex(model);

        var items = new List<ProxyStructureInfo>(Math.Min(proxies.Count, Math.Max(detailLimit, 0)));

        var placementTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        var chainDepths = new Dictionary<int, int>();
        var representationTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        var geometryItemTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        var unsupportedTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        var frames = new Dictionary<GeometryFrame, int>();
        var axisExplicit = 0;
        var refDirectionExplicit = 0;
        var objectsWithMappedItems = 0;
        var index = 0;

        foreach (var proxy in proxies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;

            var info = Describe(model, proxy, index, placementOwners, geometry);

            // Подробные карточки — только для первых detailLimit объектов,
            // но сводка собирается по всем: иначе вывод по файлу будет неполным.
            if (items.Count < detailLimit)
                items.Add(info);

            Increment(placementTypes, info.PlacementType);
            chainDepths.TryGetValue(info.ChainDepth, out var depthCount);
            chainDepths[info.ChainDepth] = depthCount + 1;

            foreach (var representation in info.Representations)
            {
                Increment(representationTypes, $"{representation.Identifier} / {representation.Type}");
                foreach (var (type, count) in representation.ItemTypes)
                    Add(geometryItemTypes, type, count);
            }

            foreach (var (type, count) in info.UnsupportedGeometryTypes)
                Add(unsupportedTypes, type, count);

            if (info.Axis is not null)
                axisExplicit++;
            if (info.RefDirection is not null)
                refDirectionExplicit++;
            if (info.MappedItems.Count > 0)
                objectsWithMappedItems++;

            frames.TryGetValue(info.Frame, out var frameCount);
            frames[info.Frame] = frameCount + 1;

            if (progress is not null && (index % 50 == 0 || index == proxies.Count))
            {
                var percent = proxies.Count > 0 ? (int)(100L * index / proxies.Count) : 100;
                progress.Report(new SwapProgress(SwapStage.Probing, percent,
                    $"Диагностика структуры: {index:N0} из {proxies.Count:N0}"));
            }
        }

        return new StructureProbeReport
        {
            SourcePath = sourcePath,
            Schema = model.SchemaVersion,
            TotalEntities = (int)Math.Min(int.MaxValue, model.Instances.Count),
            ProxiesFound = proxies.Count,
            DetailLimit = detailLimit,
            Items = items,
            PlacementTypes = placementTypes,
            ChainDepths = chainDepths,
            RepresentationTypes = representationTypes,
            GeometryItemTypes = geometryItemTypes,
            UnsupportedGeometryTypes = unsupportedTypes,
            AxisExplicit = axisExplicit,
            RefDirectionExplicit = refDirectionExplicit,
            ObjectsWithMappedItems = objectsWithMappedItems,
            Frames = frames,
        };
    }

    private static ProxyStructureInfo Describe(
        IModel model,
        IIfcBuildingElementProxy proxy,
        int index,
        IReadOnlyDictionary<int, (string Type, string? Name)> placementOwners,
        ProxyGeometryIndex geometry)
    {
        var notes = new List<string>();
        var info = new ProxyStructureInfo
        {
            Index = index,
            EntityLabel = proxy.EntityLabel,
            GlobalId = proxy.GlobalId.ToString() ?? string.Empty,
            Name = proxy.Name?.ToString(),
            IfcType = model.Metadata.ExpressType(proxy).ExpressName,
        };

        DescribePlacement(model, proxy, info, placementOwners, notes);
        DescribeGeometry(info, geometry.Get(proxy.EntityLabel), notes);
        info.Frame = DecideFrame(info, notes);
        info.Notes = notes;

        return info;
    }

    private static void DescribePlacement(
        IModel model,
        IIfcBuildingElementProxy proxy,
        ProxyStructureInfo info,
        IReadOnlyDictionary<int, (string Type, string? Name)> placementOwners,
        List<string> notes)
    {
        var placement = proxy.ObjectPlacement;
        if (placement is null)
        {
            notes.Add("ObjectPlacement не задан");
            return;
        }

        info.PlacementType = model.Metadata.ExpressType((IPersistEntity)placement).ExpressName;
        info.PlacementLabel = placement.EntityLabel;

        if (placement is not IIfcLocalPlacement local)
        {
            notes.Add($"Размещение типа {info.PlacementType} — правка размещения к нему неприменима");
            return;
        }

        info.ParentChain = BuildParentChain(model, local, placementOwners);

        if (local.RelativePlacement is not { } relative)
        {
            notes.Add("У IfcLocalPlacement не задан RelativePlacement");
            return;
        }

        info.RelativePlacementType = model.Metadata.ExpressType((IPersistEntity)relative).ExpressName;

        switch (relative)
        {
            case IIfcAxis2Placement3D placement3D:
                info.LocationLabel = placement3D.Location?.EntityLabel;
                info.LocationCoordinates = Coordinates(placement3D.Location);
                info.Axis = DirectionValues(placement3D.Axis);
                info.RefDirection = DirectionValues(placement3D.RefDirection);
                break;

            case IIfcAxis2Placement2D placement2D:
                info.LocationLabel = placement2D.Location?.EntityLabel;
                info.LocationCoordinates = Coordinates(placement2D.Location);
                info.RefDirection = DirectionValues(placement2D.RefDirection);
                notes.Add("Размещение двумерное: координаты Z у точки вставки нет");
                break;
        }
    }

    /// <summary>Перенос уже посчитанной геометрии объекта в карточку диагностики.</summary>
    private static void DescribeGeometry(ProxyStructureInfo info, ProxyGeometryInfo? geometry, List<string> notes)
    {
        if (geometry is null)
        {
            info.BoundsSource = BoundsSource.None;
            return;
        }

        info.Representations = geometry.Representations;
        info.LocalBounds = geometry.LocalBounds;
        info.BoundsSource = geometry.Source;
        info.BoundsAccuracy = geometry.Accuracy;
        info.UnsupportedGeometryTypes = geometry.UnsupportedTypes;
        info.MappedItems = geometry.MappedItems;
        info.GlobalCenter = geometry.GlobalCenter;

        notes.AddRange(geometry.Notes);
    }

    /// <summary>
    /// Ключевой вывод по объекту: несёт положение размещение или сами точки геометрии.
    /// </summary>
    private static GeometryFrame DecideFrame(ProxyStructureInfo info, List<string> notes)
    {
        if (info.Representations.Count == 0)
            return GeometryFrame.NoGeometry;

        if (info.LocalBounds is not { } bounds)
            return GeometryFrame.Unknown;

        var center = bounds.Center;
        var distance = Math.Sqrt(center.X * center.X + center.Y * center.Y + center.Z * center.Z);
        var threshold = Math.Max(FarFromOriginFactor * bounds.Diagonal, MinimumFarDistance);

        var locationIsZero = info.LocationCoordinates is null ||
                             info.LocationCoordinates.All(c => Math.Abs(c) < ZeroTolerance);

        if (distance > threshold && locationIsZero)
        {
            notes.Add($"Точка вставки нулевая, центр геометрии отстоит от неё на {distance:N1} — " +
                      "координаты объекта заданы в точках представления");
            return GeometryFrame.WorldCoordinates;
        }

        if (distance > threshold)
        {
            notes.Add($"Центр геометрии отстоит от точки вставки на {distance:N1} при ненулевом размещении — " +
                      "смешанный случай, проверить вручную");
            return GeometryFrame.Unknown;
        }

        return GeometryFrame.LocalCoordinates;
    }

    /// <summary>Кто владеет каждым размещением — чтобы в отчёте было видно площадку, здание, этаж.</summary>
    private static Dictionary<int, (string Type, string? Name)> BuildPlacementOwnerIndex(IModel model)
    {
        var owners = new Dictionary<int, (string, string?)>();

        foreach (var product in model.Instances.OfType<IIfcProduct>())
        {
            if (product.ObjectPlacement is not { } placement)
                continue;

            // Первый владелец побеждает: одно размещение может использоваться несколькими продуктами,
            // и этот факт всё равно виден по обратному индексу ссылок.
            owners.TryAdd(placement.EntityLabel, (model.Metadata.ExpressType(product).ExpressName, product.Name?.ToString()));
        }

        return owners;
    }

    private static List<PlacementChainLink> BuildParentChain(
        IModel model,
        IIfcLocalPlacement local,
        IReadOnlyDictionary<int, (string Type, string? Name)> placementOwners)
    {
        var chain = new List<PlacementChainLink>();
        var visited = new HashSet<int> { local.EntityLabel };
        var current = local.PlacementRelTo;

        while (current is not null && chain.Count < 64)
        {
            if (!visited.Add(current.EntityLabel))
                break;

            placementOwners.TryGetValue(current.EntityLabel, out var owner);
            chain.Add(new PlacementChainLink(
                current.EntityLabel,
                model.Metadata.ExpressType((IPersistEntity)current).ExpressName,
                owner.Type,
                owner.Name));

            current = (current as IIfcLocalPlacement)?.PlacementRelTo;
        }

        return chain;
    }

    private static IReadOnlyList<double>? Coordinates(IIfcCartesianPoint? point) =>
        point?.Coordinates.Select(c => (double)c).ToArray();

    private static IReadOnlyList<double>? DirectionValues(IIfcDirection? direction) =>
        direction?.DirectionRatios.Select(r => (double)r).ToArray();

    private static void Increment(Dictionary<string, int> counters, string key) => Add(counters, key, 1);

    private static void Add(Dictionary<string, int> counters, string key, int count)
    {
        counters.TryGetValue(key, out var current);
        counters[key] = current + count;
    }
}
