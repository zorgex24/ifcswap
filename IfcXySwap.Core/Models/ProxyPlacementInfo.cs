using Xbim.Common.Geometry;

namespace IfcXySwap.Core.Models;

/// <summary>
/// Строка отчёта по одному <c>IfcBuildingElementProxy</c>: что найдено, что будет (или было) изменено.
/// Заполняется анализатором и дополняется на этапе применения правки.
/// </summary>
public sealed class ProxyPlacementInfo
{
    /// <summary>Порядковый номер в отчёте, начиная с 1.</summary>
    public int Index { get; init; }

    /// <summary>Номер сущности в файле (<c>#123</c>).</summary>
    public int EntityLabel { get; init; }

    /// <summary>GlobalId объекта.</summary>
    public string GlobalId { get; init; } = string.Empty;

    /// <summary>Имя объекта (<c>Name</c>), может отсутствовать.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// Фактический IFC-тип. Для наследников <c>IfcBuildingElementProxy</c> здесь будет имя наследника —
    /// по ТЗ такие объекты обрабатываются, но факт фиксируется в отчёте.
    /// </summary>
    public string IfcType { get; init; } = string.Empty;

    /// <summary>Локальная координата X точки вставки до правки.</summary>
    public double? X { get; set; }

    /// <summary>Локальная координата Y точки вставки до правки.</summary>
    public double? Y { get; set; }

    /// <summary>Локальная координата Z; отсутствует у <c>IfcAxis2Placement2D</c>.</summary>
    public double? Z { get; set; }

    /// <summary>Локальная координата X после обмена (равна исходному Y).</summary>
    public double? NewX { get; set; }

    /// <summary>Локальная координата Y после обмена (равна исходному X).</summary>
    public double? NewY { get; set; }

    /// <summary>Глобальные координаты до правки — с учётом всей цепочки <c>PlacementRelTo</c>.</summary>
    public GlobalCoordinates? GlobalBefore { get; set; }

    /// <summary>
    /// Глобальные координаты после обмена локальных X/Y. Если размещение вложено в повёрнутое
    /// или смещённое родительское, эти значения не равны (GlobalBefore.Y, GlobalBefore.X, Z).
    /// </summary>
    public GlobalCoordinates? GlobalAfter { get; set; }

    /// <summary>
    /// Геометрический центр объекта — центр локального габарита (AABB) представления,
    /// переведённый в глобальные координаты полной матрицей размещения.
    /// </summary>
    /// <remarks>
    /// Заполняется по второму заданию и на статус объекта не влияет: обмен точки вставки
    /// работает по прежним правилам, центры пока только показываются.
    /// </remarks>
    public GlobalCoordinates? Center { get; set; }

    /// <summary>Геометрический центр после применённой правки; до правки — <c>null</c>.</summary>
    public GlobalCoordinates? CenterAfter { get; set; }

    /// <summary>Номер группы соприкасающихся объектов; <c>null</c> — группа не определена.</summary>
    public int? GroupIndex { get; set; }

    /// <summary>Сколько объектов в группе; 1 — объект стоит особняком.</summary>
    public int GroupSize { get; set; } = 1;

    /// <summary>
    /// Центр группы. В режиме <see cref="TransformScope.Group"/> именно он служит центром
    /// поворота и переносится в точку с обменянными X и Y — вместо центра самого объекта.
    /// </summary>
    public GlobalCoordinates? GroupCenter { get; set; }

    /// <summary>Центр, вокруг которого объект будет преобразован в заданной области.</summary>
    public GlobalCoordinates? PivotCenter(TransformScope scope) =>
        scope == TransformScope.Group && GroupCenter is { } group ? group : Center;

    /// <summary>Центр локального габарита — он же смещение геометрии от точки вставки.</summary>
    public GlobalCoordinates? LocalCenter { get; set; }

    /// <summary>Расстояние от точки вставки до центра геометрии.</summary>
    public double? CenterOffset { get; set; }

    /// <summary>Откуда взят габарит: Body, первое представление, готовый IfcBoundingBox.</summary>
    public BoundsSource BoundsSource { get; set; }

    /// <summary>Точность габарита: точно или приближённо.</summary>
    public BoundsAccuracy BoundsAccuracy { get; set; } = BoundsAccuracy.Exact;

    /// <summary>
    /// Полная матрица размещения объекта <c>M</c> — собственное звено плюс вся цепочка
    /// <c>PlacementRelTo</c>. Нужна, чтобы посчитать новое локальное размещение <c>L' = M' · P⁻¹</c>.
    /// </summary>
    public XbimMatrix3D? PlacementMatrix { get; set; }

    /// <summary>Матрица родительской цепочки <c>P</c> — без собственного звена объекта.</summary>
    public XbimMatrix3D? ParentMatrix { get; set; }

    /// <summary>Текущий статус объекта.</summary>
    public SwapStatus Status { get; set; }

    /// <summary>Пояснение: причина пропуска, факт клонирования сущностей, текст ошибки.</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>Размещение задано через <c>IfcAxis2Placement2D</c> (координаты только X и Y).</summary>
    public bool Is2D { get; init; }

    /// <summary>Точка вставки используется более чем одной сущностью — правка «на месте» запрещена.</summary>
    public bool PointIsShared { get; set; }

    /// <summary>Создана новая <c>IfcCartesianPoint</c> вместо правки существующей.</summary>
    public bool PointCloned { get; set; }

    /// <summary>Создан новый <c>IfcAxis2Placement</c>, т.к. исходный используется совместно.</summary>
    public bool AxisPlacementCloned { get; set; }

    /// <summary>Создан новый <c>IfcLocalPlacement</c>, т.к. исходный используется совместно.</summary>
    public bool LocalPlacementCloned { get; set; }

    /// <summary>Размещение вложено: у <c>IfcLocalPlacement</c> задан <c>PlacementRelTo</c>.</summary>
    public bool HasParentPlacement { get; set; }

    /// <summary>Добавить фразу к <see cref="Note"/>, не затирая уже накопленное.</summary>
    public void AddNote(string note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return;
        Note = string.IsNullOrEmpty(Note) ? note : Note + "; " + note;
    }
}

/// <summary>Точка в глобальной системе координат модели.</summary>
public readonly record struct GlobalCoordinates(double X, double Y, double Z);

/// <summary>Направление оси размещения — <c>Axis</c> или <c>RefDirection</c>.</summary>
public readonly record struct Direction3(double X, double Y, double Z)
{
    /// <summary>Ось Z по умолчанию, если <c>Axis</c> в файле не задана.</summary>
    public static Direction3 DefaultAxis => new(0, 0, 1);

    /// <summary>Ось X по умолчанию, если <c>RefDirection</c> в файле не задано.</summary>
    public static Direction3 DefaultRefDirection => new(1, 0, 0);

    /// <summary>Совпадает ли направление с заданным с точностью до 1e-9.</summary>
    public bool IsSameAs(Direction3 other) =>
        Math.Abs(X - other.X) < 1e-9 && Math.Abs(Y - other.Y) < 1e-9 && Math.Abs(Z - other.Z) < 1e-9;
}
