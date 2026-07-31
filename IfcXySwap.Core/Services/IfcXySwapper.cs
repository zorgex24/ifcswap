using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.IO;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Применение обмена X/Y к точкам вставки прокси и сохранение результата в новый файл.
/// </summary>
public sealed class IfcXySwapper
{
    /// <summary>
    /// Обменять локальные X и Y у всех обрабатываемых объектов отчёта.
    /// Изменения выполняются в одной транзакции; при ошибке она откатывается целиком.
    /// </summary>
    /// <returns>
    /// Число успешно обработанных объектов, включая те, у которых X == Y
    /// и результат совпал с исходным. Число реально изменившихся — в <c>SwapReport.Swapped</c>.
    /// </returns>
    /// <exception cref="NotSupportedException">Схема модели не поддерживается.</exception>
    public int Apply(
        IfcStore model,
        IReadOnlyList<ProxyPlacementInfo> items,
        CartesianPointUsageIndex usageIndex,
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

        var swapped = 0;
        var processed = 0;

        // Вне транзакции xBIM не пропустит запись.
        using var transaction = model.BeginTransaction("Swap X/Y for proxies");

        foreach (var item in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            try
            {
                if (SwapSingle(model, factory, usageIndex, item))
                    swapped++;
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
        return swapped;
    }

    /// <summary>
    /// Правка одного объекта.
    /// </summary>
    /// <remarks>
    /// Ключевое правило: сущность, на которую ссылается кто-то ещё, не мутируется, а копируется.
    /// Решение каскадное — если копируется звено цепочки, то и всё, что ниже него, тоже:
    /// клон <c>IfcLocalPlacement</c>, указывающий на общий <c>IfcAxis2Placement</c>, сдвинул бы чужие объекты
    /// ровно так же, как прямая мутация.
    /// </remarks>
    private static bool SwapSingle(
        IfcStore model,
        ISchemaEntityFactory factory,
        CartesianPointUsageIndex usageIndex,
        ProxyPlacementInfo item)
    {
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

        var coordinateCount = location.Coordinates.Count;
        if (coordinateCount < 2)
        {
            item.Status = SwapStatus.Failed;
            item.AddNote("У точки вставки меньше двух координат");
            return false;
        }

        var oldX = (double)location.X;
        var oldY = (double)location.Y;
        double? z = coordinateCount >= 3 ? (double)location.Z : null;

        var cloneLocalPlacement = usageIndex.IsShared(local);
        var cloneAxisPlacement = cloneLocalPlacement || usageIndex.IsShared(axisPlacement as IPersistEntity);
        var clonePoint = cloneAxisPlacement || usageIndex.IsShared(location);

        // 1. Точка: общая — создаём новую, своя — правим на месте. Z и размерность сохраняются.
        var targetPoint = location;
        if (clonePoint)
        {
            targetPoint = factory.NewCartesianPoint(model, oldY, oldX, z);
            item.PointCloned = true;
        }
        else
        {
            factory.SetXy(location, oldY, oldX);
        }

        // 2. Axis2Placement: Axis и RefDirection переносятся как есть — направления осей не трогаем.
        var targetAxisPlacement = axisPlacement;
        if (cloneAxisPlacement)
        {
            targetAxisPlacement = axisPlacement switch
            {
                IIfcAxis2Placement3D placement3D =>
                    factory.NewAxis2Placement3D(model, targetPoint, placement3D.Axis, placement3D.RefDirection),
                IIfcAxis2Placement2D placement2D =>
                    factory.NewAxis2Placement2D(model, targetPoint, placement2D.RefDirection),
                _ => null,
            };

            if (targetAxisPlacement is null)
            {
                item.Status = SwapStatus.Failed;
                item.AddNote("Не удалось скопировать IfcAxis2Placement");
                return false;
            }

            item.AxisPlacementCloned = true;
        }
        else if (clonePoint)
        {
            switch (axisPlacement)
            {
                case IIfcAxis2Placement3D placement3D:
                    placement3D.Location = targetPoint;
                    break;
                case IIfcAxis2Placement2D placement2D:
                    placement2D.Location = targetPoint;
                    break;
            }
        }

        // 3. LocalPlacement: родитель (PlacementRelTo) сохраняется — вложенность не меняется.
        if (cloneLocalPlacement)
        {
            var newLocal = factory.NewLocalPlacement(model, local.PlacementRelTo, targetAxisPlacement!);
            proxy.ObjectPlacement = newLocal;
            item.LocalPlacementCloned = true;
        }
        else if (cloneAxisPlacement)
        {
            local.RelativePlacement = targetAxisPlacement!;
        }

        item.X = oldX;
        item.Y = oldY;
        item.Z = z;
        item.NewX = oldY;
        item.NewY = oldX;

        // При X == Y объект прошёл штатную обработку, но результат совпадает с исходным —
        // по ТЗ он остаётся помеченным как NoChange и не попадает в число обменянных.
        item.Status = CoordinateComparison.AreEqual(oldX, oldY) ? SwapStatus.NoChange : SwapStatus.Swapped;

        if (item.PointCloned)
            item.AddNote($"Создана новая IfcCartesianPoint #{((IPersistEntity)targetPoint).EntityLabel}");
        if (item.AxisPlacementCloned)
            item.AddNote($"Создан новый IfcAxis2Placement #{((IPersistEntity)targetAxisPlacement!).EntityLabel}");
        if (item.LocalPlacementCloned)
            item.AddNote($"Создан новый IfcLocalPlacement #{proxy.ObjectPlacement!.EntityLabel}");

        return true;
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
