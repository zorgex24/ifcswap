namespace IfcXySwap.Core.Models;

/// <summary>
/// Режим преобразования объекта. Задан разделом 4 второго задания: обмен X/Y — это отражение
/// (определитель −1), а поворот на 90° — вращение (определитель +1), поэтому «повернуть форму
/// и отразить положение центра» — математически несогласованная комбинация. Режимы существуют,
/// чтобы за один прогон сравнить варианты и выбрать верный по факту.
/// </summary>
public enum TransformMode
{
    /// <summary>
    /// Запрошенный вариант: центр объекта переносится в точку с обменянными X и Y,
    /// сам объект поворачивается на 90° вокруг своего центра.
    /// Для несимметричных объектов раскладка зеркалится, а форма — нет.
    /// </summary>
    SwapCentersRotateShape,

    /// <summary>Отражение всего объекта относительно диагонали: (x, y, z) → (y, x, z).</summary>
    MirrorDiagonal,

    /// <summary>Поворот всего объекта на 90° вокруг глобального начала координат.</summary>
    RotateAboutOrigin,
}

/// <summary>
/// Что считается преобразуемым телом: отдельный объект или группа соприкасающихся объектов.
/// </summary>
/// <remarks>
/// Объекты, собранные встык в одну конструкцию (отрезки трубы, секции лотка), поодиночке
/// поворачивать нельзя: каждый повернётся вокруг своего центра, и линия рассыплется.
/// В режиме <see cref="Group"/> у всей группы одна матрица преобразования, построенная от
/// общего центра, — взаимное расположение объектов сохраняется.
/// </remarks>
public enum TransformScope
{
    /// <summary>Каждый объект преобразуется вокруг собственного геометрического центра.</summary>
    Element,

    /// <summary>Группа соприкасающихся объектов преобразуется как одно тело.</summary>
    Group,
}

/// <summary>Направление поворота на 90°, вид сверху.</summary>
public enum RotationDirection
{
    /// <summary>Против часовой стрелки (значение по умолчанию).</summary>
    CounterClockwise,

    /// <summary>По часовой стрелке.</summary>
    Clockwise,
}

/// <summary>Человекочитаемые названия для UI и отчётов.</summary>
public static class TransformModeExtensions
{
    /// <summary>Название режима.</summary>
    public static string ToDisplayString(this TransformMode mode) => mode switch
    {
        TransformMode.SwapCentersRotateShape => "Центры обменять, форму повернуть на 90°",
        TransformMode.MirrorDiagonal => "Отразить относительно диагонали",
        TransformMode.RotateAboutOrigin => "Повернуть вокруг начала координат",
        _ => mode.ToString(),
    };

    /// <summary>Название направления поворота.</summary>
    public static string ToDisplayString(this RotationDirection direction) => direction switch
    {
        RotationDirection.CounterClockwise => "Против часовой",
        RotationDirection.Clockwise => "По часовой",
        _ => direction.ToString(),
    };

    /// <summary>Название области преобразования.</summary>
    public static string ToDisplayString(this TransformScope scope) => scope switch
    {
        TransformScope.Element => "Каждый элемент отдельно",
        TransformScope.Group => "Группами соприкасающихся элементов",
        _ => scope.ToString(),
    };

    /// <summary>Зависит ли результат режима от направления поворота.</summary>
    public static bool UsesRotationDirection(this TransformMode mode) =>
        mode is TransformMode.SwapCentersRotateShape or TransformMode.RotateAboutOrigin;
}
