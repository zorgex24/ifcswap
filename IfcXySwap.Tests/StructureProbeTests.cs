using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.GeometricConstraintResource;
using Xbim.Ifc4.GeometricModelResource;
using Xbim.Ifc4.GeometryResource;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.ProductExtension;
using Xbim.Ifc4.ProfileResource;
using Xbim.Ifc4.RepresentationResource;
using Xbim.Ifc4.SharedBldgElements;
using Xbim.Ifc4.TopologyResource;

namespace IfcXySwap.Tests;

/// <summary>
/// Этап 0 второго задания: диагностика структуры файла. Главный вопрос, на который
/// отвечают эти тесты, — отличает ли утилита геометрию в локальных координатах
/// от геометрии, в которую «запечены» мировые координаты.
/// </summary>
public sealed class StructureProbeTests
{
    /// <summary>Геометрия вокруг локального нуля: положение объекта несёт размещение.</summary>
    [Fact]
    public void GeometryAroundLocalOrigin_IsReportedAsLocalCoordinates()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var proxy = TestGeometry.NewProxy(model, "Cube", TestGeometry.PlacementAt(model, 10, 20, 0));
            proxy.Representation = TestGeometry.NewShape(model, "Body", "Brep", TestGeometry.BoxBrep(model, -0.5, -0.5, -0.5, 0.5, 0.5, 0.5));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Equal(GeometryFrame.LocalCoordinates, item.Frame);
        Assert.Equal(GeometryFrame.LocalCoordinates, report.Verdict);
        Assert.Equal(0, item.LocalCenter!.Value.X, 6);
        Assert.Equal(0, item.LocalCenter!.Value.Y, 6);

        // Глобальный центр — локальный центр, проведённый через цепочку размещений.
        Assert.Equal(10, item.GlobalCenter!.Value.X, 6);
        Assert.Equal(20, item.GlobalCenter!.Value.Y, 6);
        Assert.Equal(BoundsSource.Body, item.BoundsSource);
        Assert.Equal(BoundsAccuracy.Exact, item.BoundsAccuracy);
    }

    /// <summary>
    /// Структура файла пользователя: точка вставки нулевая, а в точках представления
    /// лежат абсолютные координаты. Правка размещения тут ничего не изменит.
    /// </summary>
    [Fact]
    public void ZeroPlacementWithAbsoluteGeometry_IsReportedAsWorldCoordinates()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var proxy = TestGeometry.NewProxy(model, "Brep", TestGeometry.PlacementAt(model, 0, 0, 0));
            proxy.Representation = TestGeometry.NewShape(model, "Body", "Brep",
                TestGeometry.BoxBrep(model, 424747.28, 2196294.64, 79.43, 424747.29, 2196294.86, 79.48));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Equal(GeometryFrame.WorldCoordinates, item.Frame);
        Assert.Equal(GeometryFrame.WorldCoordinates, report.Verdict);
        Assert.Equal(1, report.WorldCoordinateObjects);
        Assert.Contains("мировых координатах", report.VerdictLine);
        Assert.Contains(item.Notes, note => note.Contains("координаты объекта заданы в точках представления"));

        var text = new StructureProbeWriter().Build(report);
        Assert.Contains("ВЫВОД", text);
        Assert.Contains("мировых координатах", text);
    }

    /// <summary>
    /// Геометрия, смещённая от точки вставки на несколько метров, — обычный локальный случай,
    /// а не мировые координаты. Смещение при этом видно в отчёте.
    /// </summary>
    [Fact]
    public void GeometryOffsetFromInsertionPoint_StaysLocalAndOffsetIsReported()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var proxy = TestGeometry.NewProxy(model, "Offset", TestGeometry.PlacementAt(model, 10, 20, 0));
            proxy.Representation = TestGeometry.NewShape(model, "Body", "Brep", TestGeometry.BoxBrep(model, 4.5, -0.5, -0.5, 5.5, 0.5, 0.5));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Equal(GeometryFrame.LocalCoordinates, item.Frame);
        Assert.Equal(5, item.LocalCenter!.Value.X, 6);
        Assert.Equal(5, item.CenterOffset!.Value, 6);
        Assert.Equal(15, item.GlobalCenter!.Value.X, 6);
    }

    /// <summary>Габарит протяжки включает и профиль, и саму протяжку.</summary>
    [Fact]
    public void ExtrudedAreaSolid_BoundsCoverProfileAndExtrusion()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var profile = model.Instances.New<IfcRectangleProfileDef>(p =>
            {
                p.ProfileType = IfcProfileTypeEnum.AREA;
                p.XDim = 2;
                p.YDim = 4;
                p.Position = model.Instances.New<IfcAxis2Placement2D>(a =>
                    a.Location = TestGeometry.Point2D(model, 0, 0));
            });

            var solid = model.Instances.New<IfcExtrudedAreaSolid>(s =>
            {
                s.SweptArea = profile;
                s.Position = model.Instances.New<IfcAxis2Placement3D>(a => a.Location = TestGeometry.Point(model, 0, 0, 0));
                s.ExtrudedDirection = model.Instances.New<IfcDirection>(d => d.SetXYZ(0, 0, 1));
                s.Depth = 3;
            });

            var proxy = TestGeometry.NewProxy(model, "Extruded", TestGeometry.PlacementAt(model, 0, 0, 0));
            proxy.Representation = TestGeometry.NewShape(model, "Body", "SweptSolid", solid);
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var bounds = Assert.Single(report.Items).LocalBounds!.Value;

        Assert.Equal(-1, bounds.MinX, 6);
        Assert.Equal(1, bounds.MaxX, 6);
        Assert.Equal(-2, bounds.MinY, 6);
        Assert.Equal(2, bounds.MaxY, 6);
        Assert.Equal(0, bounds.MinZ, 6);
        Assert.Equal(3, bounds.MaxZ, 6);
    }

    /// <summary>
    /// Общая <c>IfcRepresentationMap</c>: габарит каждого объекта считается со своим
    /// <c>MappingTarget</c>, а факт совместного использования карты попадает в отчёт.
    /// </summary>
    [Fact]
    public void SharedRepresentationMap_IsCountedAndTargetIsApplied()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var mappedShape = TestGeometry.NewShape(model, "Body", "Brep", TestGeometry.BoxBrep(model, 0, 0, 0, 1, 1, 1))
                .Representations.OfType<IfcShapeRepresentation>().First();

            var map = model.Instances.New<IfcRepresentationMap>(m =>
            {
                m.MappingOrigin = model.Instances.New<IfcAxis2Placement3D>(a => a.Location = TestGeometry.Point(model, 0, 0, 0));
                m.MappedRepresentation = mappedShape;
            });

            for (var i = 0; i < 3; i++)
            {
                var offset = i * 10;
                var mappedItem = model.Instances.New<IfcMappedItem>(item =>
                {
                    item.MappingSource = map;
                    item.MappingTarget = model.Instances.New<IfcCartesianTransformationOperator3D>(t =>
                        t.LocalOrigin = TestGeometry.Point(model, offset, 0, 0));
                });

                var proxy = TestGeometry.NewProxy(model, $"Mapped{i}", TestGeometry.PlacementAt(model, 0, 0, 0));
                proxy.Representation = TestGeometry.NewShape(model, "Body", "MappedRepresentation", mappedItem);
            }

            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);

        Assert.Equal(3, report.ProxiesFound);
        Assert.Equal(3, report.ObjectsWithMappedItems);

        foreach (var item in report.Items)
        {
            var mapped = Assert.Single(item.MappedItems);
            Assert.Equal(3, mapped.UsersInModel);
            Assert.Contains(item.Notes, note => note.Contains("общая для 3 объектов"));
        }

        // MappingTarget сдвигает каждый экземпляр независимо: 0, 10 и 20 по X.
        Assert.Equal([0.5, 10.5, 20.5], report.Items.Select(i => Math.Round(i.LocalCenter!.Value.X, 6)));
    }

    /// <summary>Неразобранный тип геометрии фиксируется в отчёте и не роняет диагностику.</summary>
    [Fact]
    public void UnsupportedGeometryType_IsRecordedWithoutThrowing()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var sphere = model.Instances.New<IfcSphere>(s =>
            {
                s.Radius = 1;
                s.Position = model.Instances.New<IfcAxis2Placement3D>(a => a.Location = TestGeometry.Point(model, 0, 0, 0));
            });

            var proxy = TestGeometry.NewProxy(model, "Sphere", TestGeometry.PlacementAt(model, 0, 0, 0));
            proxy.Representation = TestGeometry.NewShape(model, "Body", "CSG", sphere);
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Contains("IfcSphere", item.UnsupportedGeometryTypes.Keys);
        Assert.Contains("IfcSphere", report.UnsupportedGeometryTypes.Keys);
        Assert.Null(item.LocalBounds);
        Assert.Equal(GeometryFrame.Unknown, item.Frame);
    }

    /// <summary>Объект без представления помечается как «геометрии нет».</summary>
    [Fact]
    public void ProxyWithoutRepresentation_IsReportedAsNoGeometry()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            TestGeometry.NewProxy(model, "Empty", TestGeometry.PlacementAt(model, 1, 2, 3));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Equal(GeometryFrame.NoGeometry, item.Frame);
        Assert.Equal(GeometryFrame.NoGeometry, report.Verdict);
        Assert.Contains(item.Notes, note => note.Contains("нет представления"));
    }

    /// <summary>Подробные карточки ограничены заданным числом, сводка — по всем объектам.</summary>
    [Fact]
    public void DetailLimit_LimitsCardsButNotSummary()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            for (var i = 0; i < 5; i++)
                TestGeometry.NewProxy(model, $"Proxy{i}", TestGeometry.PlacementAt(model, i, 0, 0));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model, detailLimit: 2);

        Assert.Equal(5, report.ProxiesFound);
        Assert.Equal(2, report.Items.Count);
        Assert.Equal(5, report.PlacementTypes["IfcLocalPlacement"]);
        Assert.Equal(5, report.NoGeometryObjects);
    }

    /// <summary>Цепочка размещений видна в отчёте вместе с владельцем каждого звена.</summary>
    [Fact]
    public void PlacementChain_ShowsParentsAndOwners()
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            var buildingPlacement = TestGeometry.PlacementAt(model, 100, 200, 0);
            model.Instances.New<IfcBuilding>(b =>
            {
                b.GlobalId = Guid.NewGuid().ToString("N")[..22];
                b.Name = "Здание";
                b.ObjectPlacement = buildingPlacement;
            });

            TestGeometry.NewProxy(model, "Nested", TestGeometry.PlacementAt(model, 1, 2, 0, buildingPlacement));
            transaction.Commit();
        }

        var report = new IfcStructureProbe().Probe(model);
        var item = Assert.Single(report.Items);

        Assert.Equal(1, item.ChainDepth);
        var link = Assert.Single(item.ParentChain);
        Assert.Equal("IfcLocalPlacement", link.PlacementType);
        Assert.Equal("IfcBuilding", link.OwnerType);
        Assert.Equal("Здание", link.OwnerName);
        Assert.Contains("IfcBuilding", new StructureProbeWriter().Build(report));
    }
}
