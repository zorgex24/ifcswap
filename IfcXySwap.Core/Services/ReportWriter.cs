using System.Globalization;
using System.Text;
using IfcXySwap.Core.Models;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Выгрузка отчёта в CSV: разделитель «;», UTF-8 с BOM, инвариантная культура
/// (десятичный разделитель — точка). Такой файл корректно открывается в Excel.
/// </summary>
public sealed class ReportWriter
{
    private const char Separator = ';';

    private static readonly string[] Header =
    [
        "#", "EntityLabel", "GlobalId", "Name", "Тип",
        "X", "Y", "Z", "X→", "Y→",
        "Глобальные до X", "Глобальные до Y", "Глобальные до Z",
        "Глобальные после X", "Глобальные после Y", "Глобальные после Z",
        "Центр X", "Центр Y", "Центр Z", "Центр X→", "Центр Y→",
        "Смещение центра", "Источник габарита", "Точность габарита",
        "Группа", "Объектов в группе", "Центр группы X", "Центр группы Y", "Центр группы Z",
        "Статус", "Note",
    ];

    /// <summary>Записать отчёт в файл.</summary>
    public void Write(
        SwapReport report,
        string path,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        TransformScope scope = TransformScope.Group)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // UTF-8 именно с BOM: без него Excel читает файл в системной кодировке.
        File.WriteAllText(path, Build(report, mode, direction, scope), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>
    /// Сформировать содержимое CSV. Колонки центров считаются для выбранного режима —
    /// того же, что показан в таблице.
    /// </summary>
    public string Build(
        SwapReport report,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        TransformScope scope = TransformScope.Group)
    {
        ArgumentNullException.ThrowIfNull(report);

        var builder = new StringBuilder();
        builder.AppendLine(string.Join(Separator, Header.Select(Escape)));

        foreach (var item in report.Items)
        {
            // До правки колонки «после» — предпросмотр режима, после правки — записанные значения.
            var plan = item.NewX is null ? PlacementPlanner.Plan(item, mode, direction, scope) : null;

            var before = item.GlobalBefore;
            var after = item.GlobalAfter ?? plan?.GlobalLocation;
            var center = item.Center;
            // Центр объекта двигается матрицей выбранной области: у группы она построена
            // от общего центра, поэтому «свои» обменянные координаты тут не подходят.
            var newCenter = item.CenterAfter ?? plan?.GlobalCenter;

            var fields = new[]
            {
                item.Index.ToString(CultureInfo.InvariantCulture),
                item.EntityLabel.ToString(CultureInfo.InvariantCulture),
                item.GlobalId,
                item.Name ?? string.Empty,
                item.IfcType,
                Number(item.X),
                Number(item.Y),
                Number(item.Z),
                Number(item.NewX ?? plan?.Location.X),
                Number(item.NewY ?? plan?.Location.Y),
                Number(before?.X),
                Number(before?.Y),
                Number(before?.Z),
                Number(after?.X),
                Number(after?.Y),
                Number(after?.Z),
                Number(center?.X),
                Number(center?.Y),
                Number(center?.Z),
                Number(newCenter?.X),
                Number(newCenter?.Y),
                Number(item.CenterOffset),
                Describe(item.BoundsSource),
                item.BoundsSource == BoundsSource.None ? string.Empty : Describe(item.BoundsAccuracy),
                item.GroupIndex?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                item.GroupSize.ToString(CultureInfo.InvariantCulture),
                Number(item.GroupCenter?.X),
                Number(item.GroupCenter?.Y),
                Number(item.GroupCenter?.Z),
                item.Status.ToDisplayString(),
                item.Note,
            };

            builder.AppendLine(string.Join(Separator, fields.Select(Escape)));
        }

        return builder.ToString();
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

    /// <summary>Число в инвариантной культуре; пустая ячейка для отсутствующего значения.</summary>
    private static string Number(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>Экранирование по RFC 4180: кавычки и разделители заключаются в кавычки.</summary>
    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.Contains(Separator) || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        return needsQuotes ? '"' + value.Replace("\"", "\"\"") + '"' : value;
    }
}
