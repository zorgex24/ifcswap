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
        "Статус", "Note",
    ];

    /// <summary>Записать отчёт в файл.</summary>
    public void Write(SwapReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // UTF-8 именно с BOM: без него Excel читает файл в системной кодировке.
        File.WriteAllText(path, Build(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>Сформировать содержимое CSV.</summary>
    public string Build(SwapReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var builder = new StringBuilder();
        builder.AppendLine(string.Join(Separator, Header.Select(Escape)));

        foreach (var item in report.Items)
        {
            var before = item.GlobalBefore;
            var after = item.GlobalAfter;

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
                Number(item.NewX),
                Number(item.NewY),
                Number(before?.X),
                Number(before?.Y),
                Number(before?.Z),
                Number(after?.X),
                Number(after?.Y),
                Number(after?.Z),
                item.Status.ToDisplayString(),
                item.Note,
            };

            builder.AppendLine(string.Join(Separator, fields.Select(Escape)));
        }

        return builder.ToString();
    }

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
