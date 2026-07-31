namespace IfcXySwap.Core.Models;

/// <summary>
/// Результат разбора размещения одного <c>IfcBuildingElementProxy</c>.
/// </summary>
public enum SwapStatus
{
    /// <summary>Кандидат на обмен: координаты X и Y различны, размещение разобрано.</summary>
    Ready,

    /// <summary>X == Y: обрабатывается штатно, но результат идентичен исходному.</summary>
    NoChange,

    /// <summary><c>ObjectPlacement</c> отсутствует.</summary>
    NoPlacement,

    /// <summary>Размещение задано через <c>IfcGridPlacement</c> — не поддерживается.</summary>
    GridPlacementNotSupported,

    /// <summary>Тип <c>ObjectPlacement</c> не является ни LocalPlacement, ни GridPlacement.</summary>
    UnsupportedPlacement,

    /// <summary><c>RelativePlacement</c> не является Axis2Placement2D/3D.</summary>
    UnsupportedRelativePlacement,

    /// <summary>У размещения не задана точка вставки (<c>Location</c> == null).</summary>
    NoLocation,

    /// <summary>У точки вставки меньше двух координат.</summary>
    InvalidCoordinates,

    /// <summary>Обмен выполнен.</summary>
    Swapped,

    /// <summary>При применении правки произошла ошибка (подробности — в <c>Note</c>).</summary>
    Failed,
}

/// <summary>Помощники для <see cref="SwapStatus"/>.</summary>
public static class SwapStatusExtensions
{
    /// <summary>
    /// Будет ли объект обработан при применении правки.
    /// <see cref="SwapStatus.NoChange"/> считается обрабатываемым: по ТЗ такой объект
    /// проходит штатный путь, просто результат совпадает с исходным.
    /// </summary>
    public static bool IsProcessable(this SwapStatus status) =>
        status is SwapStatus.Ready or SwapStatus.NoChange;

    /// <summary>Человекочитаемое описание статуса (для UI и CSV).</summary>
    public static string ToDisplayString(this SwapStatus status) => status switch
    {
        SwapStatus.Ready => "К обмену",
        SwapStatus.NoChange => "Без изменений (X = Y)",
        SwapStatus.NoPlacement => "Нет ObjectPlacement",
        SwapStatus.GridPlacementNotSupported => "IfcGridPlacement не поддерживается",
        SwapStatus.UnsupportedPlacement => "Неподдерживаемый тип размещения",
        SwapStatus.UnsupportedRelativePlacement => "Неподдерживаемый RelativePlacement",
        SwapStatus.NoLocation => "Нет точки вставки",
        SwapStatus.InvalidCoordinates => "Некорректные координаты",
        SwapStatus.Swapped => "Обменено",
        SwapStatus.Failed => "Ошибка",
        _ => status.ToString(),
    };
}
