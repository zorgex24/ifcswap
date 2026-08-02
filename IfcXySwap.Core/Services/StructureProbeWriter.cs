using System.Globalization;
using System.Text;
using IfcXySwap.Core.Models;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Текстовое представление диагностики — для окна «Диагностика файла» и выгрузки в файл.
/// </summary>
public sealed class StructureProbeWriter
{
    private const string NumberFormat = "0.######";

    /// <summary>Записать отчёт в текстовый файл (UTF-8 с BOM — чтобы «Блокнот» не портил кириллицу).</summary>
    public void Write(StructureProbeReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, Build(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>Сформировать текст отчёта.</summary>
    public string Build(StructureProbeReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();

        text.AppendLine("ДИАГНОСТИКА СТРУКТУРЫ ФАЙЛА");
        text.AppendLine(new string('=', 78));
        text.AppendLine($"Файл:            {report.SourcePath}");
        text.AppendLine($"Схема:           {report.Schema}");
        text.AppendLine($"Всего сущностей: {report.TotalEntities:N0}");
        text.AppendLine($"Найдено прокси:  {report.ProxiesFound:N0}");
        text.AppendLine();

        text.AppendLine("ВЫВОД");
        text.AppendLine(new string('-', 78));
        text.AppendLine(report.VerdictLine);
        text.AppendLine();
        text.AppendLine($"Геометрия в локальных координатах: {report.LocalCoordinateObjects:N0}");
        text.AppendLine($"Геометрия в мировых координатах:   {report.WorldCoordinateObjects:N0}");
        text.AppendLine($"Без геометрии:                     {report.NoGeometryObjects:N0}");
        text.AppendLine();

        AppendSummary(text, report);
        AppendItems(text, report);

        return text.ToString();
    }

    private static void AppendSummary(StringBuilder text, StructureProbeReport report)
    {
        text.AppendLine("СВОДКА ПО ВСЕМ ОБЪЕКТАМ");
        text.AppendLine(new string('-', 78));

        AppendCounters(text, "Типы ObjectPlacement", report.PlacementTypes);

        text.AppendLine("Глубина цепочки PlacementRelTo:");
        if (report.ChainDepths.Count == 0)
        {
            text.AppendLine("    нет данных");
        }
        else
        {
            foreach (var (depth, count) in report.ChainDepths.OrderBy(d => d.Key))
                text.AppendLine($"    {depth} — {count:N0}");
        }

        AppendCounters(text, "Представления (Identifier / Type)", report.RepresentationTypes);
        AppendCounters(text, "Типы элементов геометрии", report.GeometryItemTypes);
        AppendCounters(text, "Не разобранные типы геометрии", report.UnsupportedGeometryTypes);

        text.AppendLine($"Оси заданы явно: Axis — {report.AxisExplicit:N0} из {report.ProxiesFound:N0}, " +
                        $"RefDirection — {report.RefDirectionExplicit:N0} из {report.ProxiesFound:N0}");
        text.AppendLine($"Объектов со ссылкой на IfcRepresentationMap: {report.ObjectsWithMappedItems:N0}");
        text.AppendLine();
    }

    private static void AppendItems(StringBuilder text, StructureProbeReport report)
    {
        text.AppendLine($"ОБЪЕКТЫ (подробно первые {report.Items.Count:N0} из {report.ProxiesFound:N0})");
        text.AppendLine(new string('-', 78));

        if (report.Items.Count == 0)
        {
            text.AppendLine("Прокси в файле не найдены.");
            return;
        }

        foreach (var item in report.Items)
        {
            text.AppendLine($"{item.Index}. #{item.EntityLabel} {item.IfcType} " +
                            $"'{item.Name ?? "—"}' {item.GlobalId}");

            text.AppendLine($"    ObjectPlacement:     {Label(item.PlacementLabel)} {item.PlacementType}");
            text.AppendLine($"    Цепочка PlacementRelTo (глубина {item.ChainDepth}): {DescribeChain(item)}");
            text.AppendLine($"    RelativePlacement:   {item.RelativePlacementType ?? "—"}");
            text.AppendLine($"    Location:            {Label(item.LocationLabel)} {Vector(item.LocationCoordinates)}");
            text.AppendLine($"    Axis:                {Direction(item.Axis, "(0; 0; 1)")}");
            text.AppendLine($"    RefDirection:        {Direction(item.RefDirection, "(1; 0; 0)")}");

            if (item.Representations.Count == 0)
            {
                text.AppendLine("    Представления:       нет");
            }
            else
            {
                foreach (var representation in item.Representations)
                {
                    var items = representation.ItemTypes.Count == 0
                        ? "нет элементов"
                        : string.Join(", ", representation.ItemTypes.Select(t => $"{t.Key} — {t.Value}"));
                    text.AppendLine($"    Представление:       '{representation.Identifier}' / " +
                                    $"'{representation.Type}': {items}");
                }
            }

            if (item.LocalBounds is { } bounds)
            {
                text.AppendLine($"    Локальный AABB:      X {Number(bounds.MinX)}…{Number(bounds.MaxX)}  " +
                                $"Y {Number(bounds.MinY)}…{Number(bounds.MaxY)}  " +
                                $"Z {Number(bounds.MinZ)}…{Number(bounds.MaxZ)}");
                text.AppendLine($"    Размер:              {Point(bounds.Size)}");
                text.AppendLine($"    Центр (локальный):   {Point(bounds.Center)}");
                text.AppendLine($"    Смещение центра от точки вставки: {Number(item.CenterOffset ?? 0)}");
            }
            else
            {
                text.AppendLine("    Локальный AABB:      не собран");
            }

            if (item.GlobalCenter is { } globalCenter)
                text.AppendLine($"    Центр (глобальный):  {Point(globalCenter)}");

            text.AppendLine($"    Источник габарита:   {Describe(item.BoundsSource)}, " +
                            $"точность: {Describe(item.BoundsAccuracy)}");

            if (item.MappedItems.Count > 0)
            {
                var maps = string.Join(", ", item.MappedItems.Select(m =>
                    $"#{m.RepresentationMapLabel} (объектов: {m.UsersInModel})"));
                text.AppendLine($"    IfcRepresentationMap: {maps}");
            }

            if (item.UnsupportedGeometryTypes.Count > 0)
            {
                text.AppendLine("    Не разобрано:        " + string.Join(", ",
                    item.UnsupportedGeometryTypes.Select(t => $"{t.Key} — {t.Value}")));
            }

            text.AppendLine($"    Вывод:               {Describe(item.Frame)}");

            foreach (var note in item.Notes)
                text.AppendLine($"    · {note}");

            text.AppendLine();
        }
    }

    private static void AppendCounters(StringBuilder text, string title, IReadOnlyDictionary<string, int> counters)
    {
        text.AppendLine($"{title}:");
        if (counters.Count == 0)
        {
            text.AppendLine("    нет");
            return;
        }

        foreach (var (key, count) in counters.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
            text.AppendLine($"    {key} — {count:N0}");
    }

    private static string DescribeChain(ProxyStructureInfo item)
    {
        if (item.ParentChain.Count == 0)
            return "размещение в корне модели";

        return string.Join(" → ", item.ParentChain.Select(link =>
        {
            var owner = link.OwnerType is null
                ? string.Empty
                : $" ({link.OwnerType}{(string.IsNullOrWhiteSpace(link.OwnerName) ? string.Empty : $" '{link.OwnerName}'")})";
            return $"#{link.PlacementLabel} {link.PlacementType}{owner}";
        }));
    }

    private static string Describe(BoundsSource source) => source switch
    {
        BoundsSource.Body => "Body",
        BoundsSource.BoundingBox => "IfcBoundingBox",
        BoundsSource.FirstAvailable => "первое представление",
        _ => "нет",
    };

    private static string Describe(BoundsAccuracy accuracy) =>
        accuracy == BoundsAccuracy.Exact ? "точно" : "приближённо";

    private static string Describe(GeometryFrame frame) => frame switch
    {
        GeometryFrame.LocalCoordinates => "геометрия в локальных координатах — положение несёт размещение",
        GeometryFrame.WorldCoordinates => "геометрия в мировых координатах — положение несут точки представления",
        GeometryFrame.NoGeometry => "геометрии нет",
        _ => "определить не удалось",
    };

    private static string Label(int? entityLabel) => entityLabel is { } value ? $"#{value}" : "—";

    private static string Direction(IReadOnlyList<double>? values, string defaultValue) =>
        values is null ? $"не задано → по умолчанию {defaultValue}" : Vector(values);

    private static string Vector(IReadOnlyList<double>? values) =>
        values is null ? "—" : "(" + string.Join("; ", values.Select(Number)) + ")";

    private static string Point(GlobalCoordinates point) =>
        $"({Number(point.X)}; {Number(point.Y)}; {Number(point.Z)})";

    private static string Number(double value) => value.ToString(NumberFormat, CultureInfo.InvariantCulture);
}
