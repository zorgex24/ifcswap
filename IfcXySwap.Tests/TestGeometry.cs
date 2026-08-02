using Xbim.Ifc;
using Xbim.Ifc4.GeometricConstraintResource;
using Xbim.Ifc4.GeometricModelResource;
using Xbim.Ifc4.GeometryResource;
using Xbim.Ifc4.RepresentationResource;
using Xbim.Ifc4.SharedBldgElements;
using Xbim.Ifc4.TopologyResource;

namespace IfcXySwap.Tests;

/// <summary>
/// Построители моделей с геометрией для тестов габаритов и центров.
/// </summary>
/// <remarks>
/// В отличие от <see cref="TestModels"/> здесь используются конкретные классы Ifc4:
/// проверяется разбор геометрии, а он одинаков для всех схем — дублировать модель
/// по схемам незачем, зато код читается без <c>dynamic</c>.
/// </remarks>
internal static class TestGeometry
{
    /// <summary>Прокси с заданным размещением.</summary>
    public static IfcBuildingElementProxy NewProxy(IfcStore model, string name, IfcLocalPlacement placement) =>
        model.Instances.New<IfcBuildingElementProxy>(proxy =>
        {
            proxy.GlobalId = Guid.NewGuid().ToString("N")[..22];
            proxy.Name = name;
            proxy.ObjectPlacement = placement;
        });

    /// <summary>Размещение в точке (x, y, z) без поворота, при необходимости вложенное.</summary>
    public static IfcLocalPlacement PlacementAt(
        IfcStore model, double x, double y, double z, IfcLocalPlacement? relativeTo = null) =>
        model.Instances.New<IfcLocalPlacement>(placement =>
        {
            placement.RelativePlacement = model.Instances.New<IfcAxis2Placement3D>(axis =>
                axis.Location = Point(model, x, y, z));
            placement.PlacementRelTo = relativeTo;
        });

    /// <summary>Размещение с явно заданными осями — для проверки поворота родителя.</summary>
    public static IfcLocalPlacement PlacementRotated(
        IfcStore model,
        double x, double y, double z,
        double refDirectionX, double refDirectionY,
        IfcLocalPlacement? relativeTo = null) =>
        model.Instances.New<IfcLocalPlacement>(placement =>
        {
            placement.RelativePlacement = model.Instances.New<IfcAxis2Placement3D>(axis =>
            {
                axis.Location = Point(model, x, y, z);
                axis.Axis = model.Instances.New<IfcDirection>(d => d.SetXYZ(0, 0, 1));
                axis.RefDirection = model.Instances.New<IfcDirection>(d => d.SetXYZ(refDirectionX, refDirectionY, 0));
            });
            placement.PlacementRelTo = relativeTo;
        });

    public static IfcCartesianPoint Point(IfcStore model, double x, double y, double z) =>
        model.Instances.New<IfcCartesianPoint>(p => p.SetXYZ(x, y, z));

    public static IfcCartesianPoint Point2D(IfcStore model, double x, double y) =>
        model.Instances.New<IfcCartesianPoint>(p => p.SetXY(x, y));

    /// <summary>Коробка из двух граней: для габарита достаточно, полноценное тело здесь не нужно.</summary>
    public static IfcFacetedBrep BoxBrep(
        IfcStore model, double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        var bottom = Face(model,
            Point(model, minX, minY, minZ), Point(model, maxX, minY, minZ),
            Point(model, maxX, maxY, minZ), Point(model, minX, maxY, minZ));

        var top = Face(model,
            Point(model, minX, minY, maxZ), Point(model, maxX, minY, maxZ),
            Point(model, maxX, maxY, maxZ), Point(model, minX, maxY, maxZ));

        var shell = model.Instances.New<IfcClosedShell>(s =>
        {
            s.CfsFaces.Add(bottom);
            s.CfsFaces.Add(top);
        });

        return model.Instances.New<IfcFacetedBrep>(brep => brep.Outer = shell);
    }

    public static IfcFace Face(IfcStore model, params IfcCartesianPoint[] points)
    {
        var loop = model.Instances.New<IfcPolyLoop>(l =>
        {
            foreach (var point in points)
                l.Polygon.Add(point);
        });

        var bound = model.Instances.New<IfcFaceOuterBound>(b =>
        {
            b.Bound = loop;
            b.Orientation = true;
        });

        return model.Instances.New<IfcFace>(f => f.Bounds.Add(bound));
    }

    /// <summary>Представление объекта с заданными идентификатором и типом.</summary>
    public static IfcProductDefinitionShape NewShape(
        IfcStore model, string identifier, string type, params IfcRepresentationItem[] items)
    {
        var representation = model.Instances.New<IfcShapeRepresentation>(r =>
        {
            r.RepresentationIdentifier = identifier;
            r.RepresentationType = type;
            foreach (var item in items)
                r.Items.Add(item);
        });

        return model.Instances.New<IfcProductDefinitionShape>(shape => shape.Representations.Add(representation));
    }

    /// <summary>Прокси с коробчатой геометрией — самый частый случай в тестах центров.</summary>
    public static IfcBuildingElementProxy NewBoxProxy(
        IfcStore model,
        string name,
        IfcLocalPlacement placement,
        double minX, double minY, double minZ,
        double maxX, double maxY, double maxZ)
    {
        var proxy = NewProxy(model, name, placement);
        proxy.Representation = NewShape(model, "Body", "Brep", BoxBrep(model, minX, minY, minZ, maxX, maxY, maxZ));
        return proxy;
    }
}
