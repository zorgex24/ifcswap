using System.Globalization;
using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;

namespace IfcXySwap.App.ViewModels;

/// <summary>
/// Строка таблицы — неизменяемый снимок <see cref="ProxyPlacementInfo"/> на момент отображения.
/// После применения правки коллекция строк пересобирается целиком.
/// </summary>
public sealed class ProxyRowViewModel
{
    private const string NumberFormat = "0.######";

    public ProxyRowViewModel(
        ProxyPlacementInfo source,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        TransformScope scope = TransformScope.Group)
    {
        ArgumentNullException.ThrowIfNull(source);

        // До правки колонки «после» показывают предпросмотр выбранного режима, после правки —
        // фактически записанные значения. Считает их один и тот же планировщик, поэтому
        // предпросмотр и результат не расходятся.
        var plan = source.NewX is null ? PlacementPlanner.Plan(source, mode, direction, scope) : null;

        // Центр объекта двигается матрицей, построенной от центра группы, — иначе в таблице
        // окажутся «свои» обменянные координаты, а в файл уйдут другие.
        var newCenter = source.CenterAfter ?? (plan?.GlobalCenter as GlobalCoordinates?);

        CenterX = Format(source.Center?.X);
        CenterY = Format(source.Center?.Y);
        CenterZ = Format(source.Center?.Z);
        NewCenterX = Format(newCenter?.X);
        NewCenterY = Format(newCenter?.Y);
        CenterOffset = Format(source.CenterOffset);
        BoundsSource = Describe(source.BoundsSource);
        BoundsAccuracy = source.BoundsSource == Core.Models.BoundsSource.None
            ? "—"
            : Describe(source.BoundsAccuracy);

        Index = source.Index;
        EntityLabel = source.EntityLabel;
        GlobalId = source.GlobalId;
        Name = source.Name;
        IfcType = source.IfcType;
        X = Format(source.X);
        Y = Format(source.Y);
        Z = Format(source.Z);
        NewX = Format(source.NewX ?? plan?.Location.X);
        NewY = Format(source.NewY ?? plan?.Location.Y);
        GlobalBefore = Format(source.GlobalBefore);
        GlobalAfter = Format(source.GlobalAfter ?? plan?.GlobalLocation);
        Group = source.GroupIndex is { } group
            ? (source.GroupSize > 1 ? $"{group} ({source.GroupSize})" : group.ToString(CultureInfo.InvariantCulture))
            : "—";
        GroupCenterX = Format(source.GroupCenter?.X);
        GroupCenterY = Format(source.GroupCenter?.Y);
        IsGrouped = source.GroupSize > 1;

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

    /// <summary>Глобальный геометрический центр по X.</summary>
    public string CenterX { get; }

    /// <summary>Глобальный геометрический центр по Y.</summary>
    public string CenterY { get; }

    /// <summary>Глобальный геометрический центр по Z.</summary>
    public string CenterZ { get; }

    /// <summary>Центр по X после преобразования в выбранном режиме.</summary>
    public string NewCenterX { get; }

    /// <summary>Центр по Y после преобразования в выбранном режиме.</summary>
    public string NewCenterY { get; }

    /// <summary>Насколько центр геометрии отстоит от точки вставки.</summary>
    public string CenterOffset { get; }

    /// <summary>Откуда взят габарит.</summary>
    public string BoundsSource { get; }

    /// <summary>Точность габарита.</summary>
    public string BoundsAccuracy { get; }

    /// <summary>Номер группы и её размер в скобках; «—» — группа не определена.</summary>
    public string Group { get; }

    /// <summary>Центр группы по X — вокруг него идёт поворот в режиме групп.</summary>
    public string GroupCenterX { get; }

    /// <summary>Центр группы по Y.</summary>
    public string GroupCenterY { get; }

    /// <summary>Объект входит в группу больше чем из одного элемента.</summary>
    public bool IsGrouped { get; }

    /// <summary>Статус для отображения.</summary>
    public string Status { get; }

    /// <summary>Пояснение.</summary>
    public string Note { get; }

    /// <summary>Объект пропущен — строка подсвечивается.</summary>
    public bool IsSkipped { get; }

    /// <summary>При правке произошла ошибка.</summary>
    public bool IsFailed { get; }

    private static string Describe(BoundsSource source) => source switch
    {
        Core.Models.BoundsSource.Body => "Body",
        Core.Models.BoundsSource.BoundingBox => "IfcBoundingBox",
        Core.Models.BoundsSource.FirstAvailable => "первое представление",
        _ => "нет",
    };

    private static string Describe(BoundsAccuracy accuracy) =>
        accuracy == Core.Models.BoundsAccuracy.Exact ? "точно" : "приближённо";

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
