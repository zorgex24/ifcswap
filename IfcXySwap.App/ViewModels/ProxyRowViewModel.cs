using System.Globalization;
using IfcXySwap.Core.Models;

namespace IfcXySwap.App.ViewModels;

/// <summary>
/// Строка таблицы — неизменяемый снимок <see cref="ProxyPlacementInfo"/> на момент отображения.
/// После применения правки коллекция строк пересобирается целиком.
/// </summary>
public sealed class ProxyRowViewModel
{
    private const string NumberFormat = "0.######";

    public ProxyRowViewModel(ProxyPlacementInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Index = source.Index;
        EntityLabel = source.EntityLabel;
        GlobalId = source.GlobalId;
        Name = source.Name;
        IfcType = source.IfcType;
        X = Format(source.X);
        Y = Format(source.Y);
        Z = Format(source.Z);
        NewX = Format(source.NewX);
        NewY = Format(source.NewY);
        GlobalBefore = Format(source.GlobalBefore);
        GlobalAfter = Format(source.GlobalAfter);
        Status = source.Status.ToDisplayString();
        Note = source.Note;
        IsSkipped = !source.Status.IsProcessable() && source.Status != SwapStatus.Swapped;
        IsFailed = source.Status == SwapStatus.Failed;
    }

    /// <summary>Порядковый номер.</summary>
    public int Index { get; }

    /// <summary>Номер сущности в файле.</summary>
    public int EntityLabel { get; }

    /// <summary>GlobalId объекта.</summary>
    public string GlobalId { get; }

    /// <summary>Имя объекта.</summary>
    public string? Name { get; }

    /// <summary>Фактический IFC-тип.</summary>
    public string IfcType { get; }

    /// <summary>Локальная X до правки.</summary>
    public string X { get; }

    /// <summary>Локальная Y до правки.</summary>
    public string Y { get; }

    /// <summary>Локальная Z (не меняется).</summary>
    public string Z { get; }

    /// <summary>Локальная X после обмена.</summary>
    public string NewX { get; }

    /// <summary>Локальная Y после обмена.</summary>
    public string NewY { get; }

    /// <summary>Глобальные координаты до правки.</summary>
    public string GlobalBefore { get; }

    /// <summary>Глобальные координаты после обмена локальных X и Y.</summary>
    public string GlobalAfter { get; }

    /// <summary>Статус для отображения.</summary>
    public string Status { get; }

    /// <summary>Пояснение.</summary>
    public string Note { get; }

    /// <summary>Объект пропущен — строка подсвечивается.</summary>
    public bool IsSkipped { get; }

    /// <summary>При правке произошла ошибка.</summary>
    public bool IsFailed { get; }

    /// <summary>Числа выводятся в инвариантной культуре — так же, как они уйдут в CSV.</summary>
    private static string Format(double? value) =>
        value?.ToString(NumberFormat, CultureInfo.InvariantCulture) ?? "—";

    private static string Format(GlobalCoordinates? value) => value is { } coordinates
        ? string.Format(CultureInfo.InvariantCulture, "{0}; {1}; {2}",
            coordinates.X.ToString(NumberFormat, CultureInfo.InvariantCulture),
            coordinates.Y.ToString(NumberFormat, CultureInfo.InvariantCulture),
            coordinates.Z.ToString(NumberFormat, CultureInfo.InvariantCulture))
        : "—";
}
