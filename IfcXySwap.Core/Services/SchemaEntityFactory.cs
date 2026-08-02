using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Создание новых сущностей и запись координат — единственное место, зависящее от конкретной схемы.
/// Вся остальная логика работает через интерфейсы <c>Xbim.Ifc4.Interfaces</c>,
/// общие для Ifc2x3, Ifc4 и Ifc4x3.
/// </summary>
internal interface ISchemaEntityFactory
{
    /// <summary>Новая <c>IfcCartesianPoint</c>. Если <paramref name="z"/> не задан — точка двумерная.</summary>
    IIfcCartesianPoint NewCartesianPoint(IModel model, double x, double y, double? z);

    /// <summary>Новый <c>IfcAxis2Placement3D</c> с указанной точкой и сохранением направлений осей.</summary>
    IIfcAxis2Placement3D NewAxis2Placement3D(IModel model, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection);

    /// <summary>Новый <c>IfcAxis2Placement2D</c> с указанной точкой и сохранением направления.</summary>
    IIfcAxis2Placement2D NewAxis2Placement2D(IModel model, IIfcCartesianPoint location, IIfcDirection? refDirection);

    /// <summary>Новый <c>IfcLocalPlacement</c>, привязанный к тому же родителю.</summary>
    IIfcLocalPlacement NewLocalPlacement(IModel model, IIfcObjectPlacement? placementRelTo, IIfcAxis2Placement relativePlacement);

    /// <summary>Новое направление; <paramref name="z"/> не задан — направление двумерное.</summary>
    IIfcDirection NewDirection(IModel model, double x, double y, double? z);

    /// <summary>
    /// Записать координаты в существующую точку, не меняя её размерность.
    /// Проверено на 6.1.605: сеттеры <c>X</c>/<c>Y</c> правят элементы <c>Coordinates</c>
    /// и не добавляют третью координату двумерной точке.
    /// </summary>
    void SetCoordinates(IIfcCartesianPoint point, double x, double y, double? z);

    /// <summary>Записать компоненты в существующее направление, не меняя его размерность.</summary>
    void SetDirectionRatios(IIfcDirection direction, double x, double y, double? z);

    /// <summary>Переписать содержимое существующего <c>IfcAxis2Placement3D</c>.</summary>
    void SetPlacement(IIfcAxis2Placement3D placement, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection);

    /// <summary>Переписать содержимое существующего <c>IfcAxis2Placement2D</c>.</summary>
    void SetPlacement(IIfcAxis2Placement2D placement, IIfcCartesianPoint location, IIfcDirection? refDirection);
}

/// <summary>Подбор фабрики по схеме модели.</summary>
internal static class SchemaEntityFactoryResolver
{
    /// <summary>
    /// Вернуть фабрику для схемы или <c>null</c>, если схема не поддерживается.
    /// </summary>
    public static ISchemaEntityFactory? Resolve(XbimSchemaVersion schema) => schema switch
    {
        XbimSchemaVersion.Ifc2X3 => new Ifc2X3EntityFactory(),
        XbimSchemaVersion.Ifc4 or XbimSchemaVersion.Ifc4x1 => new Ifc4EntityFactory(),
        XbimSchemaVersion.Ifc4x3 => new Ifc4X3EntityFactory(),
        _ => null,
    };

    /// <summary>Понятное сообщение о неподдерживаемой схеме.</summary>
    public static string DescribeUnsupported(XbimSchemaVersion schema) =>
        $"Схема {schema} не поддерживается. Утилита работает с Ifc2x3, Ifc4 и Ifc4x3.";
}

/// <summary>Фабрика для схемы Ifc2x3.</summary>
internal sealed class Ifc2X3EntityFactory : ISchemaEntityFactory
{
    public IIfcCartesianPoint NewCartesianPoint(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint>(p =>
        {
            if (z.HasValue)
                p.SetXYZ(x, y, z.Value);
            else
                p.SetXY(x, y);
        });

    public IIfcAxis2Placement3D NewAxis2Placement3D(IModel model, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement3D>(p =>
        {
            p.Location = (Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint)location;
            p.Axis = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)axis;
            p.RefDirection = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcAxis2Placement2D NewAxis2Placement2D(IModel model, IIfcCartesianPoint location, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement2D>(p =>
        {
            p.Location = (Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint)location;
            p.RefDirection = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcLocalPlacement NewLocalPlacement(IModel model, IIfcObjectPlacement? placementRelTo, IIfcAxis2Placement relativePlacement) =>
        model.Instances.New<Xbim.Ifc2x3.GeometricConstraintResource.IfcLocalPlacement>(p =>
        {
            p.PlacementRelTo = (Xbim.Ifc2x3.GeometricConstraintResource.IfcObjectPlacement?)placementRelTo;
            p.RelativePlacement = (Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement)relativePlacement;
        });

    public IIfcDirection NewDirection(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcDirection>(d =>
        {
            if (z.HasValue)
                d.SetXYZ(x, y, z.Value);
            else
                d.SetXY(x, y);
        });

    public void SetCoordinates(IIfcCartesianPoint point, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint)point;
        concrete.X = x;
        concrete.Y = y;

        // Третья координата пишется только тем точкам, у которых она уже есть:
        // двумерная точка не должна стать трёхмерной.
        if (z.HasValue && point.Coordinates.Count >= 3)
            concrete.Z = z.Value;
    }

    public void SetDirectionRatios(IIfcDirection direction, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc2x3.GeometryResource.IfcDirection)direction;
        if (z.HasValue && direction.DirectionRatios.Count >= 3)
            concrete.SetXYZ(x, y, z.Value);
        else
            concrete.SetXY(x, y);
    }

    public void SetPlacement(IIfcAxis2Placement3D placement, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement3D)placement;
        concrete.Location = (Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint)location;
        concrete.Axis = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)axis;
        concrete.RefDirection = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)refDirection;
    }

    public void SetPlacement(IIfcAxis2Placement2D placement, IIfcCartesianPoint location, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement2D)placement;
        concrete.Location = (Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint)location;
        concrete.RefDirection = (Xbim.Ifc2x3.GeometryResource.IfcDirection?)refDirection;
    }
}

/// <summary>Фабрика для схемы Ifc4 (и совместимой Ifc4x1).</summary>
internal sealed class Ifc4EntityFactory : ISchemaEntityFactory
{
    public IIfcCartesianPoint NewCartesianPoint(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc4.GeometryResource.IfcCartesianPoint>(p =>
        {
            if (z.HasValue)
                p.SetXYZ(x, y, z.Value);
            else
                p.SetXY(x, y);
        });

    public IIfcAxis2Placement3D NewAxis2Placement3D(IModel model, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc4.GeometryResource.IfcAxis2Placement3D>(p =>
        {
            p.Location = (Xbim.Ifc4.GeometryResource.IfcCartesianPoint)location;
            p.Axis = (Xbim.Ifc4.GeometryResource.IfcDirection?)axis;
            p.RefDirection = (Xbim.Ifc4.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcAxis2Placement2D NewAxis2Placement2D(IModel model, IIfcCartesianPoint location, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc4.GeometryResource.IfcAxis2Placement2D>(p =>
        {
            p.Location = (Xbim.Ifc4.GeometryResource.IfcCartesianPoint)location;
            p.RefDirection = (Xbim.Ifc4.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcLocalPlacement NewLocalPlacement(IModel model, IIfcObjectPlacement? placementRelTo, IIfcAxis2Placement relativePlacement) =>
        model.Instances.New<Xbim.Ifc4.GeometricConstraintResource.IfcLocalPlacement>(p =>
        {
            p.PlacementRelTo = (Xbim.Ifc4.GeometricConstraintResource.IfcObjectPlacement?)placementRelTo;
            p.RelativePlacement = (Xbim.Ifc4.GeometryResource.IfcAxis2Placement)relativePlacement;
        });

    public IIfcDirection NewDirection(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc4.GeometryResource.IfcDirection>(d =>
        {
            if (z.HasValue)
                d.SetXYZ(x, y, z.Value);
            else
                d.SetXY(x, y);
        });

    public void SetCoordinates(IIfcCartesianPoint point, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc4.GeometryResource.IfcCartesianPoint)point;
        concrete.X = x;
        concrete.Y = y;

        // Третья координата пишется только тем точкам, у которых она уже есть:
        // двумерная точка не должна стать трёхмерной.
        if (z.HasValue && point.Coordinates.Count >= 3)
            concrete.Z = z.Value;
    }

    public void SetDirectionRatios(IIfcDirection direction, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc4.GeometryResource.IfcDirection)direction;
        if (z.HasValue && direction.DirectionRatios.Count >= 3)
            concrete.SetXYZ(x, y, z.Value);
        else
            concrete.SetXY(x, y);
    }

    public void SetPlacement(IIfcAxis2Placement3D placement, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc4.GeometryResource.IfcAxis2Placement3D)placement;
        concrete.Location = (Xbim.Ifc4.GeometryResource.IfcCartesianPoint)location;
        concrete.Axis = (Xbim.Ifc4.GeometryResource.IfcDirection?)axis;
        concrete.RefDirection = (Xbim.Ifc4.GeometryResource.IfcDirection?)refDirection;
    }

    public void SetPlacement(IIfcAxis2Placement2D placement, IIfcCartesianPoint location, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc4.GeometryResource.IfcAxis2Placement2D)placement;
        concrete.Location = (Xbim.Ifc4.GeometryResource.IfcCartesianPoint)location;
        concrete.RefDirection = (Xbim.Ifc4.GeometryResource.IfcDirection?)refDirection;
    }
}

/// <summary>Фабрика для схемы Ifc4x3.</summary>
internal sealed class Ifc4X3EntityFactory : ISchemaEntityFactory
{
    public IIfcCartesianPoint NewCartesianPoint(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint>(p =>
        {
            if (z.HasValue)
                p.SetXYZ(x, y, z.Value);
            else
                p.SetXY(x, y);
        });

    public IIfcAxis2Placement3D NewAxis2Placement3D(IModel model, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement3D>(p =>
        {
            p.Location = (Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)location;
            p.Axis = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)axis;
            p.RefDirection = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcAxis2Placement2D NewAxis2Placement2D(IModel model, IIfcCartesianPoint location, IIfcDirection? refDirection) =>
        model.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement2D>(p =>
        {
            p.Location = (Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)location;
            p.RefDirection = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)refDirection;
        });

    public IIfcLocalPlacement NewLocalPlacement(IModel model, IIfcObjectPlacement? placementRelTo, IIfcAxis2Placement relativePlacement) =>
        model.Instances.New<Xbim.Ifc4x3.GeometricConstraintResource.IfcLocalPlacement>(p =>
        {
            p.PlacementRelTo = (Xbim.Ifc4x3.GeometricConstraintResource.IfcObjectPlacement?)placementRelTo;
            p.RelativePlacement = (Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement)relativePlacement;
        });

    public IIfcDirection NewDirection(IModel model, double x, double y, double? z) =>
        model.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcDirection>(d =>
        {
            if (z.HasValue)
                d.SetXYZ(x, y, z.Value);
            else
                d.SetXY(x, y);
        });

    public void SetCoordinates(IIfcCartesianPoint point, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)point;
        concrete.X = x;
        concrete.Y = y;

        // Третья координата пишется только тем точкам, у которых она уже есть:
        // двумерная точка не должна стать трёхмерной.
        if (z.HasValue && point.Coordinates.Count >= 3)
            concrete.Z = z.Value;
    }

    public void SetDirectionRatios(IIfcDirection direction, double x, double y, double? z)
    {
        var concrete = (Xbim.Ifc4x3.GeometryResource.IfcDirection)direction;
        if (z.HasValue && direction.DirectionRatios.Count >= 3)
            concrete.SetXYZ(x, y, z.Value);
        else
            concrete.SetXY(x, y);
    }

    public void SetPlacement(IIfcAxis2Placement3D placement, IIfcCartesianPoint location, IIfcDirection? axis, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement3D)placement;
        concrete.Location = (Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)location;
        concrete.Axis = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)axis;
        concrete.RefDirection = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)refDirection;
    }

    public void SetPlacement(IIfcAxis2Placement2D placement, IIfcCartesianPoint location, IIfcDirection? refDirection)
    {
        var concrete = (Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement2D)placement;
        concrete.Location = (Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)location;
        concrete.RefDirection = (Xbim.Ifc4x3.GeometryResource.IfcDirection?)refDirection;
    }
}
