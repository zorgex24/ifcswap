using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.IO;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Пересчёт размещений объектов под выбранный режим и сохранение результата в новый файл.
/// </summary>
/// <remarks>
/// Раздел 3.2 второго задания: правится только размещение, геометрия представления не трогается.
/// Новое локальное размещение <c>L' = M' · P⁻¹</c> раскладывается на <c>Location</c>, <c>Axis</c>
/// и <c>RefDirection</c>; направления записываются явно, иначе поворот в файл не попадёт.
///
/// Правило первого задания про общие сущности здесь только строже: клонируются
/// <c>IfcLocalPlacement</c>, <c>IfcAxis2Placement</c>, <c>IfcCartesianPoint</c> и <c>IfcDirection</c>,
/// если на них ссылается больше одного объекта.
/// </remarks>
public sealed class IfcXySwapper
{
    /// <summary>
    /// Применить преобразование ко всем обрабатываемым объектам отчёта.
    /// Изменения выполняются в одной транзакции; при ошибке она откатывается целиком.
    /// </summary>
    /// <returns>Число объектов, размещение которых было переписано.</returns>
    /// <exception cref="NotSupportedException">Схема модели не поддерживается.</exception>
    public int Apply(
        IfcStore model,
        IReadOnlyList<ProxyPlacementInfo> items,
        CartesianPointUsageIndex usageIndex,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        TransformScope scope = TransformScope.Group,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(usageIndex);

        var factory = SchemaEntityFactoryResolver.Resolve(model.SchemaVersion)
            ?? throw new NotSupportedException(SchemaEntityFactoryResolver.DescribeUnsupported(model.SchemaVersion));

        var targets = items.Where(i => i.Status.IsProcessable()).ToList();
        if (targets.Count == 0)
            return 0;

        var changed = 0;
        var processed = 0;

        // Вне транзакции xBIM не пропустит запись.
        using var transaction = model.BeginTransaction("Transform proxy placements");

        foreach (var item in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            try
            {
                if (TransformSingle(model, factory, usageIndex, item, mode, direction, scope))
                    changed++;
            }
            catch (Exception ex)
            {
                item.Status = SwapStatus.Failed;
                item.AddNote($"Ошибка при правке: {ex.Message}");
            }

            if (progress is not null && (processed % 100 == 0 || processed == targets.Count))
            {
                var percent = (int)(100L * processed / targets.Count);
                progress.Report(new SwapProgress(SwapStage.Applying, percent,
                    $"Применение правки: {processed:N0} из {targets.Count:N0}"));
            }
        }

        transaction.Commit();
        return changed;
    }

    /// <summary>Правка размещения одного объекта.</summary>
    private static bool TransformSingle(
        IfcStore model,
        ISchemaEntityFactory factory,
        CartesianPointUsageIndex usageIndex,
        ProxyPlacementInfo item,
        TransformMode mode,
        RotationDirection direction,
        TransformScope scope)
    {
        if (PlacementPlanner.Plan(item, mode, direction, scope) is not { } plan)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote("Нет данных для пересчёта размещения: не посчитан центр или матрицы");
            return false;
        }

        // Отражение (определитель −1) записать в размещение нельзя: в IfcAxis2Placement
        // ось Y выводится как Z × X, то есть тройка всегда правая. Запись «ближайшего»
        // поворота дала бы неверный, но правдоподобный файл — этого лучше не делать.
        if (!plan.IsRightHanded)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote("Отражение нельзя записать в IfcAxis2Placement: тройка осей там всегда правая. " +
                         "Для зеркального результата нужен режим правки геометрии");
            return false;
        }

        if (model.Instances[item.EntityLabel] is not IIfcBuildingElementProxy proxy)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote($"Сущность #{item.EntityLabel} не найдена в модели");
            return false;
        }

        if (proxy.ObjectPlacement is not IIfcLocalPlacement local)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote("Размещение изменилось с момента анализа");
            return false;
        }

        var axisPlacement = local.RelativePlacement;
        var location = axisPlacement switch
        {
            IIfcAxis2Placement3D placement3D => placement3D.Location,
            IIfcAxis2Placement2D placement2D => placement2D.Location,
            _ => null,
        };

        if (location is null)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote("Точка вставки не найдена");
            return false;
        }

        var is2D = axisPlacement is IIfcAxis2Placement2D;

        // Решение о клонировании каскадное: копия верхнего звена обязывает скопировать и всё,
        // что ниже, иначе правка достанется чужим объектам.
        var cloneLocalPlacement = usageIndex.IsShared(local);
        var cloneAxisPlacement = cloneLocalPlacement || usageIndex.IsShared(axisPlacement as IPersistEntity);
        var clonePoint = cloneAxisPlacement || usageIndex.IsShared(location);

        // 1. Точка вставки.
        IIfcCartesianPoint targetPoint;
        if (clonePoint)
        {
            targetPoint = factory.NewCartesianPoint(
                model, plan.Location.X, plan.Location.Y, is2D ? null : plan.Location.Z);
            item.PointCloned = true;
        }
        else
        {
            factory.SetCoordinates(location, plan.Location.X, plan.Location.Y, plan.Location.Z);
            targetPoint = location;
        }

        // 2. Направления осей. Без явной записи RefDirection поворот в файл не попадёт —
        // ровно этого не хватало первой версии.
        var existingAxis = (axisPlacement as IIfcAxis2Placement3D)?.Axis;
        var existingRefDirection = axisPlacement switch
        {
            IIfcAxis2Placement3D placement3D => placement3D.RefDirection,
            IIfcAxis2Placement2D placement2D => placement2D.RefDirection,
            _ => null,
        };

        // У IfcAxis2Placement3D действует правило WR5 (AxisAndRefDirProvision): Axis и
        // RefDirection задаются либо оба, либо ни одного. Поворот на 90° оставляет ось Z
        // значением по умолчанию, поэтому раньше в файл уходил один RefDirection — схемно
        // недопустимая пара, на которой сторонние программы либо отвергают объект, либо молча
        // теряют поворот (в самом xBIM ровно этот случай ломает ToMatrix3D, см. заметки).
        // Поэтому решение «писать оси» принимается один раз и сразу для обеих.
        var omitAxes = is2D
            ? plan.RefDirectionIsDefault
            : plan.AxisIsDefault && plan.RefDirectionIsDefault &&
              existingAxis is null && existingRefDirection is null;

        var axis = is2D
            ? null
            : ResolveDirection(
                model, factory, usageIndex, existingAxis,
                plan.Axis, omitAxes, cloneAxisPlacement, threeDimensional: true, item);

        var refDirection = ResolveDirection(
            model, factory, usageIndex, existingRefDirection,
            plan.RefDirection, omitAxes, cloneAxisPlacement, threeDimensional: !is2D, item);

        // 3. Размещение: копия или правка на месте.
        IIfcAxis2Placement targetAxisPlacement;
        if (cloneAxisPlacement)
        {
            targetAxisPlacement = is2D
                ? factory.NewAxis2Placement2D(model, targetPoint, refDirection)
                : factory.NewAxis2Placement3D(model, targetPoint, axis, refDirection);
            item.AxisPlacementCloned = true;
        }
        else
        {
            switch (axisPlacement)
            {
                case IIfcAxis2Placement3D placement3D:
                    factory.SetPlacement(placement3D, targetPoint, axis, refDirection);
                    break;
                case IIfcAxis2Placement2D placement2D:
                    factory.SetPlacement(placement2D, targetPoint, refDirection);
                    break;
            }

            targetAxisPlacement = axisPlacement!;
        }

        // 4. Собственное звено цепочки: родитель сохраняется — вложенность не меняется.
        if (cloneLocalPlacement)
        {
            var newLocal = factory.NewLocalPlacement(model, local.PlacementRelTo, targetAxisPlacement);
            proxy.ObjectPlacement = newLocal;
            item.LocalPlacementCloned = true;
        }
        else if (cloneAxisPlacement)
        {
            local.RelativePlacement = targetAxisPlacement;
        }

        item.NewX = plan.Location.X;
        item.NewY = plan.Location.Y;
        item.GlobalAfter = plan.GlobalLocation;
        item.CenterAfter = plan.GlobalCenter;
        item.Status = SwapStatus.Swapped;

        if (item.PointCloned)
            item.AddNote($"Создана новая IfcCartesianPoint #{((IPersistEntity)targetPoint).EntityLabel}");
        if (item.AxisPlacementCloned)
            item.AddNote($"Создан новый IfcAxis2Placement #{((IPersistEntity)targetAxisPlacement).EntityLabel}");
        if (item.LocalPlacementCloned)
            item.AddNote($"Создан новый IfcLocalPlacement #{proxy.ObjectPlacement!.EntityLabel}");

        return true;
    }

    /// <summary>
    /// Направление для записи в размещение: существующее правится, общее клонируется,
    /// отсутствующее создаётся — если только вызывающий не решил оси не записывать вовсе.
    /// </summary>
    /// <param name="omit">
    /// Оси в файл не пишутся: значения совпадают с принятыми по умолчанию и в исходном
    /// размещении их тоже не было. Решение принимается сразу для пары <c>Axis</c>/<c>RefDirection</c>
    /// — по отдельности их записывать нельзя (WR5 у <c>IfcAxis2Placement3D</c>).
    /// </param>
    private static IIfcDirection? ResolveDirection(
        IfcStore model,
        ISchemaEntityFactory factory,
        CartesianPointUsageIndex usageIndex,
        IIfcDirection? existing,
        Direction3 value,
        bool omit,
        bool forceNew,
        bool threeDimensional,
        ProxyPlacementInfo item)
    {
        // Значение по умолчанию не записываем: файл остаётся чище, смысл тот же.
        if (existing is null && omit)
            return null;

        double? z = threeDimensional ? value.Z : null;

        if (existing is null || forceNew || usageIndex.IsShared(existing))
        {
            if (existing is not null && !forceNew)
                item.AddNote($"IfcDirection #{existing.EntityLabel} используется совместно — создана копия");

            return factory.NewDirection(model, value.X, value.Y, z);
        }

        factory.SetDirectionRatios(existing, value.X, value.Y, z);
        return existing;
    }

    /// <summary>
    /// Сохранить модель в новый файл в формате STEP (<c>.ifc</c>).
    /// </summary>
    /// <remarks>
    /// xBIM перезаписывает файл целиком: меняются заголовок, порядок и нумерация сущностей,
    /// форматирование чисел. Diff с исходником будет большим независимо от объёма правки.
    /// </remarks>
    /// <exception cref="ArgumentException">Путь сохранения совпадает с исходным.</exception>
    public void Save(
        IfcStore model,
        string outputPath,
        string? sourcePath = null,
        IProgress<SwapProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (!string.IsNullOrWhiteSpace(sourcePath) && IsSamePath(sourcePath, outputPath))
            throw new ArgumentException("Файл назначения совпадает с исходным. Исходный файл не перезаписывается.", nameof(outputPath));

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        progress?.Report(new SwapProgress(SwapStage.Saving, null, $"Сохранение в {Path.GetFileName(outputPath)}"));

        var format = string.Equals(Path.GetExtension(outputPath), ".ifczip", StringComparison.OrdinalIgnoreCase)
            ? StorageType.IfcZip
            : StorageType.Ifc;

        model.SaveAs(outputPath, format, (percent, _) =>
            progress?.Report(new SwapProgress(SwapStage.Saving, percent, "Сохранение файла")));

        progress?.Report(new SwapProgress(SwapStage.Done, 100, $"Сохранено: {outputPath}"));
    }

    /// <summary>Сравнение путей с учётом регистронезависимости Windows и относительных сегментов.</summary>
    public static bool IsSamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
            return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }
}
