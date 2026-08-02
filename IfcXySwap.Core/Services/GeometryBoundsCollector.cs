using IfcXySwap.Core.Models;
using Xbim.Common;
using Xbim.Common.Geometry;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Core.Services;

/// <summary>Результат обхода представления.</summary>
/// <param name="Bounds">Габарит в системе координат представления либо <c>null</c>, если точек не нашлось.</param>
/// <param name="ItemTypes">Типы элементов <c>Items</c> верхнего уровня с количеством.</param>
/// <param name="UnsupportedTypes">Типы, которые обход не разобрал.</param>
/// <param name="RepresentationMaps">Номера <c>IfcRepresentationMap</c>, на которые сослался объект.</param>
/// <param name="Approximate">Габарит содержит огрубления (тела вращения, булевы операции и т.п.).</param>
internal sealed record GeometryScan(
    Bounds3D? Bounds,
    IReadOnlyDictionary<string, int> ItemTypes,
    IReadOnlyDictionary<string, int> UnsupportedTypes,
    IReadOnlyList<int> RepresentationMaps,
    bool Approximate);

/// <summary>
/// Сбор осепараллельного габарита представления собственным обходом — без <c>Xbim.Geometry</c>.
/// </summary>
/// <remarks>
/// Точность габарита сознательно принесена в жертву предсказуемости: тела вращения, булевы
/// операции и незнакомые типы огрубляются или пропускаются, но обход никогда не падает —
/// неразобранный тип попадает в <see cref="GeometryScan.UnsupportedTypes"/> и виден в отчёте.
/// Матрицы применяются в строчной (row-vector) записи, как и в <see cref="PlacementMath"/>:
/// произведение <c>A * B</c> означает «сначала A, затем B».
/// </remarks>
internal sealed class GeometryBoundsCollector
{
    /// <summary>Защита от зацикленных карт представления и глубокой вложенности булевых операций.</summary>
    private const int MaxDepth = 16;

    private readonly IModel _model;
    private readonly Dictionary<string, int> _itemTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _unsupportedTypes = new(StringComparer.Ordinal);
    private readonly List<int> _representationMaps = [];

    private double _minX = double.MaxValue, _minY = double.MaxValue, _minZ = double.MaxValue;
    private double _maxX = double.MinValue, _maxY = double.MinValue, _maxZ = double.MinValue;
    private bool _hasPoints;
    private bool _approximate;

    public GeometryBoundsCollector(IModel model) => _model = model ?? throw new ArgumentNullException(nameof(model));

    /// <summary>Обойти представление и собрать габарит его элементов.</summary>
    public GeometryScan Scan(IIfcRepresentation representation)
    {
        ArgumentNullException.ThrowIfNull(representation);

        foreach (var item in representation.Items)
        {
            Increment(_itemTypes, TypeName(item));
            CollectItem(item, XbimMatrix3D.Identity, 0);
        }

        return new GeometryScan(
            _hasPoints ? new Bounds3D(_minX, _minY, _minZ, _maxX, _maxY, _maxZ) : null,
            _itemTypes,
            _unsupportedTypes,
            _representationMaps,
            _approximate);
    }

    private void CollectItem(IIfcRepresentationItem? item, XbimMatrix3D transform, int depth)
    {
        if (item is null || depth > MaxDepth)
            return;

        switch (item)
        {
            // Готовый габарит — самый дешёвый и точный путь.
            case IIfcBoundingBox box:
                CollectBoundingBox(box, transform);
                break;

            case IIfcFacetedBrep brep:
                CollectFaces(brep.Outer?.CfsFaces, transform);
                break;

            case IIfcAdvancedBrep advanced:
                // Вершины дают габарит не меньше реального: криволинейные грани могут выступать наружу.
                _approximate = true;
                CollectFaces(advanced.Outer?.CfsFaces, transform);
                break;

            case IIfcFaceBasedSurfaceModel faceBased:
                foreach (var faceSet in faceBased.FbsmFaces)
                    CollectFaces(faceSet.CfsFaces, transform);
                break;

            case IIfcShellBasedSurfaceModel shellBased:
                foreach (var shell in shellBased.SbsmBoundary)
                {
                    if (shell is IIfcConnectedFaceSet connected)
                        CollectFaces(connected.CfsFaces, transform);
                    else
                        Increment(_unsupportedTypes, TypeName(shell as IPersistEntity));
                }

                break;

            case IIfcConnectedFaceSet connectedFaceSet:
                CollectFaces(connectedFaceSet.CfsFaces, transform);
                break;

            case IIfcTessellatedFaceSet tessellated:
                // Плоский список координат берётся напрямую — разворачивать в грани незачем.
                CollectPointList(tessellated.Coordinates, transform);
                break;

            case IIfcExtrudedAreaSolid extruded:
                CollectExtrudedAreaSolid(extruded, transform, depth);
                break;

            case IIfcRevolvedAreaSolid revolved:
                CollectRevolvedAreaSolid(revolved, transform, depth);
                break;

            case IIfcBooleanResult boolean:
                // Габарит первого операнда не меньше реального — отсечения только уменьшают тело.
                _approximate = true;
                CollectBooleanOperand(boolean.FirstOperand, transform, depth + 1);
                break;

            case IIfcMappedItem mapped:
                CollectMappedItem(mapped, transform, depth);
                break;

            case IIfcGeometricSet geometricSet:
                foreach (var element in geometricSet.Elements)
                    CollectGeometricSetElement(element, transform, depth);
                break;

            case IIfcCurve curve:
                CollectCurve(curve, transform, depth);
                break;

            case IIfcPoint point:
                CollectPoint(point, transform);
                break;

            // Стиль не является геометрией и в габарит не входит.
            case IIfcStyledItem:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(item));
                break;
        }
    }

    private void CollectFaces(IEnumerable<IIfcFace>? faces, XbimMatrix3D transform)
    {
        if (faces is null)
            return;

        foreach (var face in faces)
        {
            foreach (var bound in face.Bounds)
                CollectLoop(bound.Bound, transform);
        }
    }

    private void CollectLoop(IIfcLoop? loop, XbimMatrix3D transform)
    {
        switch (loop)
        {
            case IIfcPolyLoop polyLoop:
                foreach (var point in polyLoop.Polygon)
                    AddPoint(point, transform);
                break;

            case IIfcVertexLoop vertexLoop:
                if (vertexLoop.LoopVertex is IIfcVertexPoint vertexPoint)
                    CollectPoint(vertexPoint.VertexGeometry, transform);
                break;

            case IIfcEdgeLoop edgeLoop:
                foreach (var edge in edgeLoop.EdgeList)
                {
                    if (edge.EdgeStart is IIfcVertexPoint start)
                        CollectPoint(start.VertexGeometry, transform);
                    if (edge.EdgeEnd is IIfcVertexPoint end)
                        CollectPoint(end.VertexGeometry, transform);
                }

                break;

            case null:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(loop));
                break;
        }
    }

    private void CollectBoundingBox(IIfcBoundingBox box, XbimMatrix3D transform)
    {
        if (box.Corner is not { } corner)
            return;

        var x = (double)corner.X;
        var y = (double)corner.Y;
        var z = corner.Coordinates.Count >= 3 ? (double)corner.Z : 0d;

        AddPoint(x, y, z, transform);
        AddPoint(x + (double)box.XDim, y + (double)box.YDim, z + (double)box.ZDim, transform);
    }

    private void CollectPointList(IIfcCartesianPointList? pointList, XbimMatrix3D transform)
    {
        switch (pointList)
        {
            case IIfcCartesianPointList3D list3D:
                foreach (var coordinates in list3D.CoordList)
                {
                    var values = coordinates.Select(c => (double)c).ToArray();
                    if (values.Length >= 3)
                        AddPoint(values[0], values[1], values[2], transform);
                }

                break;

            case IIfcCartesianPointList2D list2D:
                foreach (var coordinates in list2D.CoordList)
                {
                    var values = coordinates.Select(c => (double)c).ToArray();
                    if (values.Length >= 2)
                        AddPoint(values[0], values[1], 0d, transform);
                }

                break;

            case null:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(pointList));
                break;
        }
    }

    private void CollectExtrudedAreaSolid(IIfcExtrudedAreaSolid extruded, XbimMatrix3D transform, int depth)
    {
        var solidTransform = Multiply(PlacementMatrix(extruded.Position), transform);

        // Основание профиля.
        CollectProfile(extruded.SweptArea, solidTransform, depth + 1);

        // Тот же профиль, сдвинутый вдоль направления протяжки, — вторая «крышка» тела.
        var direction = DirectionValues(extruded.ExtrudedDirection) ?? [0d, 0d, 1d];
        var length = (double)extruded.Depth;
        var offset = XbimMatrix3D.CreateTranslation(
            direction[0] * length,
            direction[1] * length,
            direction.Length >= 3 ? direction[2] * length : 0d);

        CollectProfile(extruded.SweptArea, Multiply(offset, solidTransform), depth + 1);
    }

    private void CollectRevolvedAreaSolid(IIfcRevolvedAreaSolid revolved, XbimMatrix3D transform, int depth)
    {
        // Огрубление по ТЗ: тело вращения заменяется габаритом окружности вращения.
        _approximate = true;

        var solidTransform = Multiply(PlacementMatrix(revolved.Position), transform);

        var profile = new GeometryBoundsCollector(_model);
        profile.CollectProfile(revolved.SweptArea, XbimMatrix3D.Identity, depth + 1);
        MergeUnsupported(profile);

        if (profile.Result() is not { } profileBounds)
            return;

        // Ось вращения задаётся точкой; радиус берём как максимальное удаление профиля от неё.
        var axisPoint = revolved.Axis?.Location;
        var axisX = axisPoint is null ? 0d : (double)axisPoint.X;
        var axisY = axisPoint is null ? 0d : (double)axisPoint.Y;

        var radius = Math.Max(
            Math.Max(Math.Abs(profileBounds.MinX - axisX), Math.Abs(profileBounds.MaxX - axisX)),
            Math.Max(Math.Abs(profileBounds.MinY - axisY), Math.Abs(profileBounds.MaxY - axisY)));

        AddPoint(axisX - radius, axisY - radius, profileBounds.MinZ, solidTransform);
        AddPoint(axisX + radius, axisY + radius, profileBounds.MaxZ, solidTransform);
    }

    private void CollectBooleanOperand(IIfcBooleanOperand? operand, XbimMatrix3D transform, int depth)
    {
        switch (operand)
        {
            case IIfcRepresentationItem item:
                CollectItem(item, transform, depth);
                break;

            case null:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(operand as IPersistEntity));
                break;
        }
    }

    private void CollectMappedItem(IIfcMappedItem mapped, XbimMatrix3D transform, int depth)
    {
        var map = mapped.MappingSource;
        if (map is null)
            return;

        _representationMaps.Add(map.EntityLabel);

        // Порядок: система карты (MappingOrigin), затем преобразование в цель (MappingTarget),
        // затем накопленное преобразование вызывающего.
        var mapTransform = Multiply(
            Multiply(PlacementMatrix(map.MappingOrigin), TransformationOperatorMatrix(mapped.MappingTarget)),
            transform);

        if (map.MappedRepresentation is not { } representation)
            return;

        foreach (var item in representation.Items)
            CollectItem(item, mapTransform, depth + 1);
    }

    private void CollectGeometricSetElement(IIfcGeometricSetSelect? element, XbimMatrix3D transform, int depth)
    {
        switch (element)
        {
            case IIfcCurve curve:
                CollectCurve(curve, transform, depth + 1);
                break;

            case IIfcPoint point:
                CollectPoint(point, transform);
                break;

            case null:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(element as IPersistEntity));
                break;
        }
    }

    private void CollectProfile(IIfcProfileDef? profile, XbimMatrix3D transform, int depth)
    {
        if (profile is null || depth > MaxDepth)
            return;

        switch (profile)
        {
            case IIfcArbitraryClosedProfileDef closed:
                CollectCurve(closed.OuterCurve, transform, depth + 1);
                break;

            case IIfcArbitraryOpenProfileDef open:
                CollectCurve(open.Curve, transform, depth + 1);
                break;

            case IIfcRectangleProfileDef rectangle:
                AddProfileBox(rectangle.Position, (double)rectangle.XDim / 2, (double)rectangle.YDim / 2, transform);
                break;

            case IIfcCircleProfileDef circle:
                AddProfileBox(circle.Position, (double)circle.Radius, (double)circle.Radius, transform);
                break;

            case IIfcIShapeProfileDef iShape:
                AddProfileBox(iShape.Position, (double)iShape.OverallWidth / 2, (double)iShape.OverallDepth / 2, transform);
                break;

            case IIfcCompositeProfileDef composite:
                foreach (var part in composite.Profiles)
                    CollectProfile(part, transform, depth + 1);
                break;

            case IIfcDerivedProfileDef derived:
                // Оператор преобразования не разбираем — габарит родительского профиля не меньше.
                _approximate = true;
                CollectProfile(derived.ParentProfile, transform, depth + 1);
                break;

            default:
                Increment(_unsupportedTypes, TypeName(profile));
                break;
        }
    }

    private void CollectCurve(IIfcCurve? curve, XbimMatrix3D transform, int depth)
    {
        if (curve is null || depth > MaxDepth)
            return;

        switch (curve)
        {
            case IIfcPolyline polyline:
                foreach (var point in polyline.Points)
                    AddPoint(point, transform);
                break;

            case IIfcIndexedPolyCurve indexed:
                CollectPointList(indexed.Points, transform);
                break;

            case IIfcCompositeCurve composite:
                foreach (var segment in composite.Segments)
                    CollectCurve(segment.ParentCurve, transform, depth + 1);
                break;

            case IIfcTrimmedCurve trimmed:
                // Габарит базовой кривой не меньше габарита её обрезка.
                _approximate = true;
                CollectCurve(trimmed.BasisCurve, transform, depth + 1);
                break;

            case IIfcCircle circle:
                AddProfileBox(circle.Position as IIfcAxis2Placement2D, (double)circle.Radius, (double)circle.Radius, transform);
                if (circle.Position is IIfcAxis2Placement3D placement3D)
                    AddPoint(placement3D.Location, transform);
                break;

            default:
                Increment(_unsupportedTypes, TypeName(curve));
                break;
        }
    }

    private void CollectPoint(IIfcPoint? point, XbimMatrix3D transform)
    {
        switch (point)
        {
            case IIfcCartesianPoint cartesian:
                AddPoint(cartesian, transform);
                break;

            case null:
                break;

            default:
                Increment(_unsupportedTypes, TypeName(point));
                break;
        }
    }

    /// <summary>Прямоугольник вокруг начала профиля — общий случай для параметрических профилей.</summary>
    private void AddProfileBox(IIfcAxis2Placement2D? position, double halfX, double halfY, XbimMatrix3D transform)
    {
        var profileTransform = Multiply(PlacementMatrix(position), transform);
        AddPoint(-halfX, -halfY, 0d, profileTransform);
        AddPoint(halfX, halfY, 0d, profileTransform);
    }

    private void AddPoint(IIfcCartesianPoint? point, XbimMatrix3D transform)
    {
        if (point is null || point.Coordinates.Count < 2)
            return;

        AddPoint(
            (double)point.X,
            (double)point.Y,
            point.Coordinates.Count >= 3 ? (double)point.Z : 0d,
            transform);
    }

    private void AddPoint(double x, double y, double z, XbimMatrix3D transform)
    {
        var transformed = transform.Transform(new XbimPoint3D(x, y, z));

        _minX = Math.Min(_minX, transformed.X);
        _minY = Math.Min(_minY, transformed.Y);
        _minZ = Math.Min(_minZ, transformed.Z);
        _maxX = Math.Max(_maxX, transformed.X);
        _maxY = Math.Max(_maxY, transformed.Y);
        _maxZ = Math.Max(_maxZ, transformed.Z);
        _hasPoints = true;
    }

    private Bounds3D? Result() =>
        _hasPoints ? new Bounds3D(_minX, _minY, _minZ, _maxX, _maxY, _maxZ) : null;

    private void MergeUnsupported(GeometryBoundsCollector other)
    {
        foreach (var (type, count) in other._unsupportedTypes)
        {
            _unsupportedTypes.TryGetValue(type, out var current);
            _unsupportedTypes[type] = current + count;
        }

        _approximate |= other._approximate;
    }

    /// <summary>Матрица размещения (2D или 3D); для <c>null</c> — единичная.</summary>
    private static XbimMatrix3D PlacementMatrix(IIfcAxis2Placement? placement) => PlacementMath.ToMatrix(placement);

    /// <summary>
    /// Матрица <c>IfcCartesianTransformationOperator</c> — оси, масштаб и перенос.
    /// Строчная запись: строки 1–3 — оси, четвёртая — перенос.
    /// </summary>
    private XbimMatrix3D TransformationOperatorMatrix(IIfcCartesianTransformationOperator? operatorDefinition)
    {
        if (operatorDefinition is null)
            return XbimMatrix3D.Identity;

        var axis1 = DirectionValues(operatorDefinition.Axis1) ?? [1d, 0d, 0d];
        var axis2 = DirectionValues(operatorDefinition.Axis2) ?? [0d, 1d, 0d];
        var axis3 = operatorDefinition is IIfcCartesianTransformationOperator3D operator3D
            ? DirectionValues(operator3D.Axis3) ?? [0d, 0d, 1d]
            : [0d, 0d, 1d];

        var scale = operatorDefinition.Scale is { } value ? (double)value : 1d;
        if (Math.Abs(scale) < 1e-12)
            scale = 1d;

        // Неравномерный масштаб по осям здесь не поддерживается — габарит станет приблизительным.
        if (operatorDefinition is IIfcCartesianTransformationOperator3DnonUniform)
            _approximate = true;

        var origin = operatorDefinition.LocalOrigin;
        var originX = origin is null ? 0d : (double)origin.X;
        var originY = origin is null ? 0d : (double)origin.Y;
        var originZ = origin is null || origin.Coordinates.Count < 3 ? 0d : (double)origin.Z;

        return new XbimMatrix3D(
            axis1[0] * scale, Component(axis1, 1) * scale, Component(axis1, 2) * scale, 0,
            Component(axis2, 0) * scale, axis2[1] * scale, Component(axis2, 2) * scale, 0,
            Component(axis3, 0) * scale, Component(axis3, 1) * scale, Component(axis3, 2) * scale, 0,
            originX, originY, originZ, 1);
    }

    private static double Component(IReadOnlyList<double> values, int index) =>
        index < values.Count ? values[index] : 0d;

    private static double[]? DirectionValues(IIfcDirection? direction)
    {
        if (direction is null)
            return null;

        var values = direction.DirectionRatios.Select(r => (double)r).ToArray();
        return values.Length == 0 ? null : values;
    }

    /// <summary>Строчная запись: сначала <paramref name="first"/>, затем <paramref name="second"/>.</summary>
    private static XbimMatrix3D Multiply(XbimMatrix3D first, XbimMatrix3D second) => first * second;

    private static void Increment(Dictionary<string, int> counters, string type)
    {
        counters.TryGetValue(type, out var current);
        counters[type] = current + 1;
    }

    private string TypeName(object? entity) => entity is IPersistEntity persist
        ? _model.Metadata.ExpressType(persist).ExpressName
        : entity?.GetType().Name ?? "null";
}
