using System.Collections;
using System.Reflection;
using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Common.Metadata;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Обратный индекс ссылок: сколько сущностей модели ссылается на каждую
/// <c>IfcCartesianPoint</c>, <c>IfcLocalPlacement</c> и <c>IfcAxis2Placement2D/3D</c>.
/// </summary>
/// <remarks>
/// Одна и та же точка вставки может использоваться несколькими размещениями и геометрией
/// (<c>IfcPolyline.Points</c>, <c>IfcVertexPoint</c>, <c>IfcTriangulatedFaceSet</c> и т.д.).
/// Правка такой точки «на месте» сдвинула бы чужие объекты, поэтому перед изменением
/// нужно знать число ссылок.
///
/// Индекс строится обходом всех сущностей модели и чтением их <em>явных</em> (EXPRESS explicit)
/// атрибутов через метаданные xBIM. Это дороже, чем перебор известных типов, зато не зависит
/// от схемы и не пропускает экзотические ссылки на точки.
/// </remarks>
public sealed class CartesianPointUsageIndex
{
    private readonly Dictionary<int, int> _referenceCounts;

    private CartesianPointUsageIndex(Dictionary<int, int> referenceCounts) => _referenceCounts = referenceCounts;

    /// <summary>Число просканированных сущностей.</summary>
    public int ScannedEntities { get; private init; }

    /// <summary>Число сущностей, попавших в индекс (точки и размещения).</summary>
    public int TrackedEntities => _referenceCounts.Count;

    /// <summary>
    /// Сколько сущностей ссылается на сущность с указанным номером.
    /// Ноль означает, что на неё не ссылается никто (осиротевшая сущность).
    /// </summary>
    public int GetReferenceCount(int entityLabel) =>
        _referenceCounts.TryGetValue(entityLabel, out var count) ? count : 0;

    /// <summary>
    /// Используется ли сущность более чем одной другой сущностью.
    /// Для таких сущностей правка «на месте» запрещена — нужно клонирование.
    /// </summary>
    public bool IsShared(IPersistEntity? entity) =>
        entity is not null && GetReferenceCount(entity.EntityLabel) > 1;

    /// <summary>
    /// Построить индекс по модели. Операция только на чтение.
    /// </summary>
    public static CartesianPointUsageIndex Build(
        IModel model,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        var counts = new Dictionary<int, int>();
        var propertyCache = new Dictionary<Type, PropertyInfo[]>();
        var scanned = 0;

        var total = model.Instances.Count;
        var reportEvery = (int)Math.Max(1, total / 100);

        foreach (var entity in model.Instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scanned++;

            foreach (var property in GetReferenceProperties(model, entity, propertyCache))
            {
                object? value;
                try
                {
                    value = property.GetValue(entity);
                }
                catch (Exception)
                {
                    // Повреждённый или неполный атрибут не должен ломать индексацию:
                    // пропущенная ссылка сделает решение лишь консервативнее (меньше «общих» точек),
                    // поэтому дополнительно перестраховываемся в IfcXySwapper.
                    continue;
                }

                if (value is null)
                    continue;

                if (value is IPersistEntity referenced)
                {
                    Count(counts, referenced);
                }
                else if (value is IEnumerable enumerable and not string)
                {
                    foreach (var item in enumerable)
                    {
                        if (item is IPersistEntity nested)
                            Count(counts, nested);
                    }
                }
            }

            if (progress is not null && scanned % reportEvery == 0)
            {
                var percent = total > 0 ? (int)(100L * scanned / total) : 0;
                progress.Report(new SwapProgress(SwapStage.Indexing, percent,
                    $"Индексация ссылок: {scanned:N0} из {total:N0} сущностей"));
            }
        }

        progress?.Report(new SwapProgress(SwapStage.Indexing, 100,
            $"Индексация завершена: {scanned:N0} сущностей, отслеживается {counts.Count:N0}"));

        return new CartesianPointUsageIndex(counts) { ScannedEntities = scanned };
    }

    /// <summary>
    /// Учитывать ссылки только на те сущности, решение по которым мы принимаем:
    /// точки вставки, звенья цепочки размещения и направления осей.
    /// </summary>
    /// <remarks>
    /// <c>IfcDirection</c> добавлен вместе с правкой по второму заданию: она записывает
    /// <c>Axis</c> и <c>RefDirection</c>, а направления в файлах переиспользуются особенно часто —
    /// мутация общего направления развернула бы чужие объекты.
    /// </remarks>
    private static void Count(Dictionary<int, int> counts, IPersistEntity entity)
    {
        if (entity is not (IIfcCartesianPoint or IIfcObjectPlacement or IIfcAxis2Placement2D
            or IIfcAxis2Placement3D or IIfcDirection))
        {
            return;
        }

        counts.TryGetValue(entity.EntityLabel, out var current);
        counts[entity.EntityLabel] = current + 1;
    }

    /// <summary>
    /// Явные атрибуты типа, способные содержать ссылку на сущность (напрямую или коллекцией).
    /// Инверсные и производные атрибуты исключены: они не создают ссылок в файле.
    /// </summary>
    private static PropertyInfo[] GetReferenceProperties(
        IModel model,
        IPersistEntity entity,
        Dictionary<Type, PropertyInfo[]> cache)
    {
        var type = entity.GetType();
        if (cache.TryGetValue(type, out var cached))
            return cached;

        ExpressType expressType;
        try
        {
            expressType = model.Metadata.ExpressType(entity);
        }
        catch (Exception)
        {
            return cache[type] = Array.Empty<PropertyInfo>();
        }

        var properties = expressType.Properties.Values
            .Where(p => p.IsExplicit && !p.IsInverse && !p.IsDerived)
            .Select(p => p.PropertyInfo)
            .Where(CanHoldEntityReference)
            .ToArray();

        return cache[type] = properties;
    }

    /// <summary>
    /// Отсеиваем строки, числа, enum-ы и измеряемые величины — читать их бессмысленно и дорого.
    /// Всё остальное (сущности, select-типы, коллекции) проверяем по факту во время обхода.
    /// </summary>
    private static bool CanHoldEntityReference(PropertyInfo property)
    {
        var type = property.PropertyType;
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        if (underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(string) || underlying == typeof(decimal))
            return false;

        // Значимые типы xBIM (IfcLengthMeasure, IfcLabel, …) сущностей не содержат.
        if (underlying.IsValueType && !typeof(IEnumerable).IsAssignableFrom(underlying))
            return false;

        return true;
    }
}
