using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Common.Geometry;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Разбор модели без единой правки: находит все <c>IfcBuildingElementProxy</c>,
/// определяет для каждого точку вставки, статус и координаты — локальные и глобальные.
/// </summary>
public sealed class IfcAnalyzer
{
    /// <summary>
    /// Собрать отчёт-кандидат по модели. Модель не изменяется.
    /// </summary>
    /// <param name="model">Открытая модель.</param>
    /// <param name="usageIndex">
    /// Обратный индекс ссылок. Нужен, чтобы заранее сказать, потребуется ли клонирование сущностей.
    /// </param>
    /// <param name="sourcePath">Путь к исходному файлу — только для отчёта.</param>
    /// <param name="groups">
    /// Разбиение на группы соприкасающихся объектов. Только заполняет строки отчёта: на статус
    /// объекта группа не влияет, а используется правкой в режиме <see cref="TransformScope.Group"/>.
    /// </param>
    public SwapReport Analyze(
        IModel model,
        CartesianPointUsageIndex usageIndex,
        string sourcePath = "",
        ProxyGeometryIndex? geometry = null,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default,
        ProxyGroupIndex? groups = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(usageIndex);

        // Выборка по интерфейсу — работает одинаково для Ifc2x3, Ifc4 и Ifc4x3
        // и заодно захватывает наследников IfcBuildingElementProxy.
        var proxies = model.Instances.OfType<IIfcBuildingElementProxy>().ToList();

        var items = new List<ProxyPlacementInfo>(proxies.Count);
        var index = 0;

        foreach (var proxy in proxies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;

            items.Add(Describe(model, proxy, index, usageIndex,
                geometry?.Get(proxy.EntityLabel), groups?.Get(proxy.EntityLabel)));

            if (progress is not null && (index % 200 == 0 || index == proxies.Count))
            {
                var percent = proxies.Count > 0 ? (int)(100L * index / proxies.Count) : 100;
                progress.Report(new SwapProgress(SwapStage.Analyzing, percent,
                    $"Анализ размещений: {index:N0} из {proxies.Count:N0}"));
            }
        }

        return new SwapReport
        {
            SourcePath = sourcePath,
            Schema = model.SchemaVersion,
            TotalEntities = (int)Math.Min(int.MaxValue, model.Instances.Count),
            ProxiesFound = proxies.Count,
            Items = items,
            Groups = groups?.Groups ?? Array.Empty<ProxyGroupInfo>(),
            GroupTolerance = groups?.Tolerance ?? ProxyGroupIndex.DefaultTolerance,
        };
    }

    /// <summary>
    /// Разобрать размещение одного объекта и заполнить строку отчёта.
    /// </summary>
    private static ProxyPlacementInfo Describe(
        IModel model,
        IIfcBuildingElementProxy proxy,
        int index,
        CartesianPointUsageIndex usageIndex,
        ProxyGeometryInfo? geometry,
        ProxyGroupInfo? group)
    {
        var placement = proxy.ObjectPlacement;
        var is2D = (placement as IIfcLocalPlacement)?.RelativePlacement is IIfcAxis2Placement2D;

        var info = new ProxyPlacementInfo
        {
            Index = index,
            EntityLabel = proxy.EntityLabel,
            GlobalId = proxy.GlobalId.ToString() ?? string.Empty,
            Name = proxy.Name?.ToString(),
            IfcType = model.Metadata.ExpressType(proxy).ExpressName,
            Is2D = is2D,
        };

        var geometryProblem = FillGeometry(info, geometry);
        FillGroup(info, group);

        switch (placement)
        {
            case null:
                info.Status = SwapStatus.NoPlacement;
                info.AddNote("У объекта не задан ObjectPlacement");
                return info;

            case IIfcGridPlacement:
                info.Status = SwapStatus.GridPlacementNotSupported;
                info.AddNote("Размещение по координационной сетке (IfcGridPlacement) не обрабатывается");
                return info;

            case IIfcLocalPlacement local:
                DescribeLocalPlacement(local, info, usageIndex);
                break;

            default:
                info.Status = SwapStatus.UnsupportedPlacement;
                info.AddNote($"Тип размещения {model.Metadata.ExpressType((IPersistEntity)placement).ExpressName} не поддерживается");
                return info;
        }

        // Проблемы размещения важнее: если объект и так не обрабатывается, причину не подменяем.
        if (info.Status == SwapStatus.Ready && geometryProblem is { } problem)
            info.Status = problem;

        return info;
    }

    /// <summary>
    /// Габарит и геометрический центр объекта.
    /// </summary>
    /// <returns>
    /// Статус-препятствие, если центр посчитать не по чему: по второму заданию правка идёт
    /// от геометрического центра, поэтому без него объект не обрабатывается.
    /// </returns>
    private static SwapStatus? FillGeometry(ProxyPlacementInfo info, ProxyGeometryInfo? geometry)
    {
        if (geometry is null || !geometry.HasRepresentation)
        {
            info.BoundsSource = BoundsSource.None;
            info.AddNote(geometry is null
                ? "Геометрия объекта не проанализирована"
                : string.Join("; ", geometry.Notes));
            return SwapStatus.NoGeometry;
        }

        info.Center = geometry.GlobalCenter;
        info.LocalCenter = geometry.LocalCenter;
        info.CenterOffset = geometry.CenterOffset;
        info.BoundsSource = geometry.Source;
        info.BoundsAccuracy = geometry.Accuracy;

        // Причины, по которым габарит неточен или не собран, пользователь должен видеть
        // в той же строке таблицы, что и сам центр.
        foreach (var note in geometry.Notes)
            info.AddNote(note);

        if (geometry.LocalBounds is not null)
            return null;

        if (geometry.UnsupportedTypes.Count > 0)
        {
            info.AddNote("Не разобраны типы геометрии: " + string.Join(", ",
                geometry.UnsupportedTypes.Select(t => $"{t.Key} — {t.Value}")));
            return SwapStatus.GeometryNotSupported;
        }

        info.AddNote("Габарит представления пуст — центр посчитать не по чему");
        return SwapStatus.NoGeometry;
    }

    /// <summary>
    /// Группа объекта. На статус не влияет — объект без группы просто преобразуется поодиночке.
    /// </summary>
    private static void FillGroup(ProxyPlacementInfo info, ProxyGroupInfo? group)
    {
        if (group is null)
            return;

        info.GroupIndex = group.Index;
        info.GroupSize = group.Size;
        info.GroupCenter = group.Center;

        if (!group.IsSingle)
        {
            info.AddNote($"Группа {group.Index}: объектов {group.Size} — " +
                         "в режиме групп поворот идёт вокруг общего центра");
        }
    }

    /// <summary>Разбор <c>IfcLocalPlacement</c>: точка вставки, координаты, необходимость клонирования.</summary>
    private static void DescribeLocalPlacement(
        IIfcLocalPlacement local,
        ProxyPlacementInfo info,
        CartesianPointUsageIndex usageIndex)
    {
        info.HasParentPlacement = local.PlacementRelTo is not null;

        IIfcCartesianPoint? location;
        switch (local.RelativePlacement)
        {
            case IIfcAxis2Placement3D placement3D:
                location = placement3D.Location;
                break;
            case IIfcAxis2Placement2D placement2D:
                location = placement2D.Location;
                break;
            default:
                info.Status = SwapStatus.UnsupportedRelativePlacement;
                info.AddNote("RelativePlacement не является IfcAxis2Placement2D/3D");
                return;
        }

        if (location is null)
        {
            info.Status = SwapStatus.NoLocation;
            info.AddNote("У размещения не задана точка вставки");
            return;
        }

        var coordinateCount = location.Coordinates.Count;
        if (coordinateCount < 2)
        {
            info.Status = SwapStatus.InvalidCoordinates;
            info.AddNote($"У точки #{location.EntityLabel} задано координат: {coordinateCount}");
            return;
        }

        var x = (double)location.X;
        var y = (double)location.Y;
        double? z = coordinateCount >= 3 ? (double)location.Z : null;

        info.X = x;
        info.Y = y;
        info.Z = z;

        var parentChain = PlacementMath.GetParentChainMatrix(local);
        info.GlobalBefore = PlacementMath.ToGlobal(parentChain, x, y, z ?? 0d);

        // Матрицы сохраняются для пересчёта размещения: L' = M' · P⁻¹.
        info.ParentMatrix = parentChain;
        info.PlacementMatrix = PlacementMath.GetChainMatrix(local);

        info.PointIsShared = usageIndex.IsShared(location);
        info.Status = SwapStatus.Ready;

        DescribeSharingNotes(local, location, info, usageIndex);
    }

    /// <summary>Заранее предупредить пользователя о клонировании общих сущностей размещения.</summary>
    private static void DescribeSharingNotes(
        IIfcLocalPlacement local,
        IIfcCartesianPoint location,
        ProxyPlacementInfo info,
        CartesianPointUsageIndex usageIndex)
    {
        var localShared = usageIndex.IsShared(local);
        var axisShared = usageIndex.IsShared(local.RelativePlacement as IPersistEntity);

        if (localShared)
            info.AddNote($"IfcLocalPlacement #{local.EntityLabel} используется совместно — будет создана копия");
        else if (axisShared)
            info.AddNote($"IfcAxis2Placement #{((IPersistEntity)local.RelativePlacement!).EntityLabel} используется совместно — будет создана копия");
        else if (info.PointIsShared)
            info.AddNote($"Ссылок на точку #{location.EntityLabel}: {usageIndex.GetReferenceCount(location.EntityLabel)} — будет создана новая");
    }
}
