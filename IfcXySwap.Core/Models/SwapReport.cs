using Xbim.Common.Step21;

namespace IfcXySwap.Core.Models;

/// <summary>
/// Сводка по файлу: схема, объёмы, сколько объектов будет (или было) изменено
/// и по каким причинам остальные пропущены.
/// </summary>
public sealed class SwapReport
{
    /// <summary>Путь к исходному файлу.</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>Схема IFC, определённая по модели.</summary>
    public XbimSchemaVersion Schema { get; init; }

    /// <summary>Всего сущностей в модели.</summary>
    public int TotalEntities { get; init; }

    /// <summary>Найдено экземпляров <c>IfcBuildingElementProxy</c> (включая наследников).</summary>
    public int ProxiesFound { get; init; }

    /// <summary>Строки отчёта по каждому найденному прокси.</summary>
    public IReadOnlyList<ProxyPlacementInfo> Items { get; init; } = Array.Empty<ProxyPlacementInfo>();

    /// <summary>Группы соприкасающихся объектов, найденные при открытии файла.</summary>
    public IReadOnlyList<ProxyGroupInfo> Groups { get; init; } = Array.Empty<ProxyGroupInfo>();

    /// <summary>Допуск, с которым построены группы (в единицах длины модели).</summary>
    public double GroupTolerance { get; init; }

    /// <summary>Групп, объединивших больше одного объекта.</summary>
    public int MultiMemberGroups => Groups.Count(g => !g.IsSingle);

    /// <summary>Объектов, попавших в группы больше чем из одного элемента.</summary>
    public int GroupedProxies => Groups.Where(g => !g.IsSingle).Sum(g => g.Size);

    /// <summary>Сколько объектов будет обработано (включая <see cref="SwapStatus.NoChange"/>).</summary>
    public int Processable => Items.Count(i => i.Status.IsProcessable());

    /// <summary>Сколько объектов реально изменит координаты.</summary>
    public int WillChange => Items.Count(i => i.Status == SwapStatus.Ready);

    /// <summary>Сколько объектов уже обменяно (после применения правки).</summary>
    public int Swapped => Items.Count(i => i.Status == SwapStatus.Swapped);

    /// <summary>Сколько объектов пропущено.</summary>
    public int Skipped => Items.Count(i => !i.Status.IsProcessable() && i.Status != SwapStatus.Swapped);

    /// <summary>Разбивка пропущенных по причинам.</summary>
    public IReadOnlyDictionary<SwapStatus, int> SkipReasons => Items
        .Where(i => !i.Status.IsProcessable() && i.Status != SwapStatus.Swapped)
        .GroupBy(i => i.Status)
        .ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Сколько объектов потребовали создания новой <c>IfcCartesianPoint</c>.</summary>
    public int PointsCloned => Items.Count(i => i.PointCloned);

    /// <summary>Сколько объектов потребовали клонирования размещения.</summary>
    public int PlacementsCloned => Items.Count(i => i.AxisPlacementCloned || i.LocalPlacementCloned);

    /// <summary>
    /// Типы объектов, отличные от самого <c>IfcBuildingElementProxy</c> — наследники,
    /// попавшие в выборку по интерфейсу. По ТЗ их надо обработать и зафиксировать.
    /// </summary>
    public IReadOnlyList<string> DerivedTypesFound => Items
        .Select(i => i.IfcType)
        .Where(t => !string.Equals(t, "IfcBuildingElementProxy", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Есть ли смысл сохранять файл.</summary>
    public bool CanSave => ProxiesFound > 0 && Processable > 0;

    /// <summary>
    /// Причина, по которой сохранение невозможно, либо <c>null</c>, если сохранять можно.
    /// </summary>
    public string? BlockingReason
    {
        get
        {
            if (ProxiesFound == 0)
                return "В файле не найдено ни одного IfcBuildingElementProxy — сохранять нечего.";
            if (Processable != 0)
                return null;

            var reasons = string.Join(", ", SkipReasons.Select(r => $"{r.Key.ToDisplayString()} — {r.Value}"));
            return $"Найдено прокси: {ProxiesFound}, но ни один не может быть обработан. Причины: {reasons}.";
        }
    }
}
