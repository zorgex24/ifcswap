namespace IfcXySwap.Core.Models;

/// <summary>
/// Результат разбора размещения одного <c>IfcBuildingElementProxy</c>.
/// </summary>
public enum SwapStatus
{
    /// <summary>Кандидат на правку: размещение разобрано и геометрический центр посчитан.</summary>
    Ready,

    /// <summary><c>ObjectPlacement</c> отсутствует.</summary>
    NoPlacement,

    /// <summary>
    /// У объекта нет представления — геометрический центр считать не по чему.
    /// </summary>
    NoGeometry,

    /// <summary>
    /// Тип геометрии не разобран сборщиком габаритов; конкретные типы перечислены в <c>Note</c>.
    /// </summary>
    GeometryNotSupported,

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

    /// <summary>Правка выполнена и записана в размещение.</summary>
    Swapped,

    /// <summary>При применении правки произошла ошибка (подробности — в <c>Note</c>).</summary>
    Failed,
}

/// <summary>Помощники для <see cref="SwapStatus"/>.</summary>
public static class SwapStatusExtensions
{
    /// <summary>Будет ли объект обработан при применении правки.</summary>
    public static bool IsProcessable(this SwapStatus status) => status is SwapStatus.Ready;

    /// <summary>Человекочитаемое описание статуса (для UI и CSV).</summary>
    public static string ToDisplayString(this SwapStatus status) => status switch
    {
        SwapStatus.Ready => "К правке",
        SwapStatus.NoPlacement => "Нет ObjectPlacement",
        SwapStatus.NoGeometry => "Нет геометрии",
        SwapStatus.GeometryNotSupported => "Геометрия не разобрана",
        SwapStatus.GridPlacementNotSupported => "IfcGridPlacement не поддерживается",
        SwapStatus.UnsupportedPlacement => "Неподдерживаемый тип размещения",
        SwapStatus.UnsupportedRelativePlacement => "Неподдерживаемый RelativePlacement",
        SwapStatus.NoLocation => "Нет точки вставки",
        SwapStatus.InvalidCoordinates => "Некорректные координаты",
        SwapStatus.Swapped => "Изменено",
        SwapStatus.Failed => "Ошибка",
        _ => status.ToString(),
    };
}
