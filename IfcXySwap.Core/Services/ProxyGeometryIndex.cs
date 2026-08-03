using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Common.Geometry;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Габариты и центры геометрии всех прокси модели, посчитанные один раз.
/// </summary>
/// <remarks>
/// Обход представлений — самая дорогая часть разбора, а нужен он и анализатору (центры в таблице),
/// и диагностике (вывод о системе координат). Поэтому индекс строится единожды при открытии файла
/// и передаётся обоим. Модель только читается.
/// </remarks>
public sealed class ProxyGeometryIndex
{
    private readonly Dictionary<int, ProxyGeometryInfo> _byEntityLabel;

    private ProxyGeometryIndex(
        Dictionary<int, ProxyGeometryInfo> byEntityLabel,
        IReadOnlyDictionary<int, int> representationMapUsers)
    {
        _byEntityLabel = byEntityLabel;
        RepresentationMapUsers = representationMapUsers;
    }

    /// <summary>Сколько объектов ссылается на каждую <c>IfcRepresentationMap</c>.</summary>
    public IReadOnlyDictionary<int, int> RepresentationMapUsers { get; }

    /// <summary>Число объектов в индексе.</summary>
    public int Count => _byEntityLabel.Count;

    /// <summary>Геометрия объекта по номеру сущности либо <c>null</c>, если объекта нет в индексе.</summary>
    public ProxyGeometryInfo? Get(int entityLabel) =>
        _byEntityLabel.TryGetValue(entityLabel, out var info) ? info : null;

    /// <summary>Построить индекс по всем <c>IfcBuildingElementProxy</c> модели.</summary>
    public static ProxyGeometryIndex Build(
        IModel model,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        var mapUsers = BuildRepresentationMapUsageIndex(model);
        var proxies = model.Instances.OfType<IIfcBuildingElementProxy>().ToList();
        var result = new Dictionary<int, ProxyGeometryInfo>(proxies.Count);
        var scanned = 0;

        foreach (var proxy in proxies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scanned++;

            result[proxy.EntityLabel] = Describe(model, proxy, mapUsers);

            if (progress is not null && (scanned % 50 == 0 || scanned == proxies.Count))
            {
                var percent = proxies.Count > 0 ? (int)(100L * scanned / proxies.Count) : 100;
                progress.Report(new SwapProgress(SwapStage.Measuring, percent,
                    $"Габариты геометрии: {scanned:N0} из {proxies.Count:N0}"));
            }
        }

        return new ProxyGeometryIndex(result, mapUsers);
    }

    private static ProxyGeometryInfo Describe(
        IModel model,
        IIfcBuildingElementProxy proxy,
        IReadOnlyDictionary<int, int> mapUsers)
    {
        var notes = new List<string>();
        var representations = proxy.Representation?.Representations.ToList() ?? [];

        if (representations.Count == 0)
        {
            notes.Add("У объекта нет представления");
            return new ProxyGeometryInfo
            {
                EntityLabel = proxy.EntityLabel,
                HasRepresentation = false,
                Source = BoundsSource.None,
                Notes = notes,
            };
        }

        var described = representations
            .Select(representation =>
            {
                var scan = new GeometryBoundsCollector(model).Scan(representation);
                return new RepresentationInfo(
                    representation.RepresentationIdentifier?.ToString() ?? "—",
                    representation.RepresentationType?.ToString() ?? "—",
                    scan.ItemTypes);
            })
            .ToList();

        // Габарит берём по "Body"; при его отсутствии — по первому доступному, отметив это.
        var body = representations.FirstOrDefault(r =>
            string.Equals(r.RepresentationIdentifier?.ToString(), "Body", StringComparison.OrdinalIgnoreCase));

        var target = body ?? representations[0];
        if (body is null)
            notes.Add($"Представления 'Body' нет — габарит взят по '{target.RepresentationIdentifier?.ToString() ?? "—"}'");

        var targetScan = new GeometryBoundsCollector(model).Scan(target);

        var mappedItems = targetScan.RepresentationMaps
            .Distinct()
            .Select(label => new MappedItemInfo(label, mapUsers.TryGetValue(label, out var users) ? users : 1))
            .ToList();

        foreach (var mapped in mappedItems.Where(m => m.UsersInModel > 1))
        {
            notes.Add($"IfcRepresentationMap #{mapped.RepresentationMapLabel} общая для {mapped.UsersInModel} объектов — " +
                      "правка её геометрии сдвинет остальные");
        }

        if (targetScan.Bounds is null && targetScan.UnsupportedTypes.Count > 0)
        {
            notes.Add("Габарит не собран: " + string.Join(", ",
                targetScan.UnsupportedTypes.Select(t => $"{t.Key} — {t.Value}")));
        }

        var info = new ProxyGeometryInfo
        {
            EntityLabel = proxy.EntityLabel,
            HasRepresentation = true,
            Representations = described,
            LocalBounds = targetScan.Bounds,
            Source = targetScan.Bounds is null ? BoundsSource.None : (body is null ? BoundsSource.FirstAvailable : BoundsSource.Body),
            Accuracy = targetScan.Approximate ? BoundsAccuracy.Approximate : BoundsAccuracy.Exact,
            UnsupportedTypes = targetScan.UnsupportedTypes,
            MappedItems = mappedItems,
            Notes = notes,
        };

        if (info.LocalCenter is { } center)
        {
            // Локальный ноль объекта — его точка вставки, поэтому центр переводится в глобальные
            // координаты полной матрицей размещения, включая собственное звено.
            var matrix = PlacementMath.GetChainMatrix(proxy.ObjectPlacement);
            info.GlobalCenter = PlacementMath.ToGlobal(matrix, center.X, center.Y, center.Z);
            info.GlobalBounds = ToGlobalBounds(info.LocalBounds!.Value, matrix);
        }

        return info;
    }

    /// <summary>
    /// Осепараллельная оболочка локального габарита, проведённого через размещение.
    /// Поворот размещения превращает коробку в наклонённую, поэтому берутся все восемь углов.
    /// </summary>
    private static Bounds3D ToGlobalBounds(Bounds3D local, XbimMatrix3D matrix)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var x in new[] { local.MinX, local.MaxX })
        foreach (var y in new[] { local.MinY, local.MaxY })
        foreach (var z in new[] { local.MinZ, local.MaxZ })
        {
            var corner = matrix.Transform(new XbimPoint3D(x, y, z));
            minX = Math.Min(minX, corner.X);
            minY = Math.Min(minY, corner.Y);
            minZ = Math.Min(minZ, corner.Z);
            maxX = Math.Max(maxX, corner.X);
            maxY = Math.Max(maxY, corner.Y);
            maxZ = Math.Max(maxZ, corner.Z);
        }

        return new Bounds3D(minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static Dictionary<int, int> BuildRepresentationMapUsageIndex(IModel model)
    {
        var users = new Dictionary<int, int>();

        foreach (var mapped in model.Instances.OfType<IIfcMappedItem>())
        {
            if (mapped.MappingSource is not { } map)
                continue;

            users.TryGetValue(map.EntityLabel, out var current);
            users[map.EntityLabel] = current + 1;
        }

        return users;
    }
}
