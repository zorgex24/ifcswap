using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;

namespace IfcXySwap.Tests;

/// <summary>
/// Поведение обмена X/Y на синтетических моделях.
/// </summary>
public sealed class SwapBehaviourTests
{
    /// <summary>Тест 1: простое размещение — X и Y меняются местами, Z остаётся прежним.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void SimpleLocalPlacement_SwapsXy_AndKeepsZ(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 10, 20, 30));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        Assert.Equal(1, session.Report.ProxiesFound);
        Assert.Equal(1, session.Report.WillChange);

        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var coordinates = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Proxy"));

        Assert.Equal(20d, coordinates.X, precision: 9);
        Assert.Equal(10d, coordinates.Y, precision: 9);
        Assert.Equal(30d, coordinates.Z);
    }

    /// <summary>
    /// Тест 2: точка вставки, общая с объектом другого типа — создаётся новая точка,
    /// чужой объект остаётся на месте.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void SharedCartesianPoint_ClonesPoint_AndLeavesOtherObjectInPlace(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            var sharedPoint = TestModels.NewPoint(model, 10, 20, 30);

            TestModels.NewProxy(model, "Proxy",
                TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(model, sharedPoint)));

            // Стена ссылается на ту же самую точку через собственное размещение.
            TestModels.NewProduct(model, "IfcWall", "Wall",
                TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(model, sharedPoint)));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        var item = Assert.Single(session.Report.Items);
        Assert.True(item.PointIsShared, "Точка должна быть распознана как общая");

        session.ApplyAndSave(output);
        Assert.True(session.Report.Items[0].PointCloned, "Для общей точки должна создаваться новая");

        using var saved = OpenSaved(output);

        var proxy = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Proxy"));
        Assert.Equal(20d, proxy.X, precision: 9);
        Assert.Equal(10d, proxy.Y, precision: 9);
        Assert.Equal(30d, proxy.Z);

        var wall = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Wall"));
        Assert.Equal(10d, wall.X, precision: 9);
        Assert.Equal(20d, wall.Y, precision: 9);
        Assert.Equal(30d, wall.Z);
    }

    /// <summary>
    /// Точка, используемая геометрией (<c>IfcPolyline</c>), тоже считается общей —
    /// иначе правка сдвинула бы контур.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void PointUsedByGeometry_IsTreatedAsShared(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            var sharedPoint = TestModels.NewPoint(model, 1, 2, 3);
            TestModels.NewProxy(model, "Proxy",
                TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(model, sharedPoint)));
            TestModels.NewPolyline(model, sharedPoint, TestModels.NewPoint(model, 5, 6, 7));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.True(item.PointIsShared, "Ссылка из IfcPolyline должна попадать в индекс использования");

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var polyline = saved.Instances.OfType<IIfcPolyline>().Single();
        var first = polyline.Points.First();

        Assert.Equal(1d, (double)first.X, precision: 9);
        Assert.Equal(2d, (double)first.Y, precision: 9);
    }

    /// <summary>Тест 3: у прокси нет <c>ObjectPlacement</c> — объект пропускается без исключения.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void ProxyWithoutPlacement_IsSkipped(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewProxy(model, "NoPlacement");
            TestModels.NewProxy(model, "Placed", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        });

        using var session = IfcSwapSession.Open(source.Path);

        var skipped = session.Report.Items.Single(i => i.Name == "NoPlacement");
        Assert.Equal(SwapStatus.NoPlacement, skipped.Status);
        Assert.Equal(1, session.Report.Skipped);
        Assert.Equal(1, session.Report.WillChange);

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        Assert.Equal(SwapStatus.NoPlacement, session.Report.Items.Single(i => i.Name == "NoPlacement").Status);
        Assert.Equal(1, session.Report.Swapped);
    }

    /// <summary>Тест 4: в файле нет прокси — отчёт пуст, выходной файл не создаётся.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void ModelWithoutProxies_ProducesEmptyReport_AndSavesNothing(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewProduct(model, "IfcWall", "Wall", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        Assert.Equal(0, session.Report.ProxiesFound);
        Assert.Empty(session.Report.Items);
        Assert.False(session.Report.CanSave);
        Assert.NotNull(session.Report.BlockingReason);

        Assert.Throws<InvalidOperationException>(() => session.ApplyAndSave(output));
        Assert.False(File.Exists(output), "Выходной файл не должен создаваться");
    }

    /// <summary>
    /// Файл, где ни один прокси не обрабатывается, тоже не сохраняется —
    /// и причина указывается явно.
    /// </summary>
    [Fact]
    public void ModelWhereNothingIsProcessable_IsNotSaved()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            TestModels.NewProxy(model, "NoPlacement");
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        Assert.Equal(1, session.Report.ProxiesFound);
        Assert.False(session.Report.CanSave);
        Assert.Contains("ни один не может быть обработан", session.Report.BlockingReason);

        Assert.Throws<InvalidOperationException>(() => session.ApplyAndSave(output));
        Assert.False(File.Exists(output));
    }

    /// <summary>Тест 5: одна и та же модель в Ifc2x3 и Ifc4 даёт одинаковый результат.</summary>
    [Fact]
    public void SameModelInIfc2X3AndIfc4_ProducesSameResult()
    {
        var results = new Dictionary<XbimSchemaVersion, List<(string Name, double X, double Y, double? Z, SwapStatus Status)>>();

        foreach (var schema in new[] { XbimSchemaVersion.Ifc2X3, XbimSchemaVersion.Ifc4 })
        {
            using var source = BuildModel(schema, BuildMixedContent);
            using var session = IfcSwapSession.Open(source.Path);
            var output = source.Sibling("out.ifc");
            session.ApplyAndSave(output);

            using var saved = OpenSaved(output);
            results[schema] = saved.Instances.OfType<IIfcBuildingElementProxy>()
                .Where(p => p.ObjectPlacement is not null)
                .Select(p =>
                {
                    var coordinates = TestModels.GetPlacementCoordinates(p);
                    var status = session.Report.Items.Single(i => i.Name == p.Name?.ToString()).Status;
                    return (Name: p.Name?.ToString() ?? string.Empty, coordinates.X, coordinates.Y, coordinates.Z, Status: status);
                })
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .ToList();
        }

        Assert.NotEmpty(results[XbimSchemaVersion.Ifc4]);
        Assert.Equal(results[XbimSchemaVersion.Ifc2X3], results[XbimSchemaVersion.Ifc4]);
    }

    /// <summary>Тест 6: <c>IfcAxis2Placement2D</c> обрабатывается, третья координата не появляется.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void Axis2Placement2D_IsSwapped_WithoutGainingZ(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            var placement = TestModels.NewLocalPlacement(model,
                TestModels.NewAxis2D(model, TestModels.NewPoint(model, 4, 7)));
            TestModels.NewProxy(model, "Flat", placement);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.True(item.Is2D);
        Assert.Null(item.Z);
        Assert.Equal(SwapStatus.Ready, item.Status);

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var product = TestModels.GetProductByName(saved, "Flat");
        var location = ((IIfcAxis2Placement2D)((IIfcLocalPlacement)product.ObjectPlacement!).RelativePlacement).Location;

        Assert.Equal(2, location.Coordinates.Count);
        Assert.Equal(7d, (double)location.X, precision: 9);
        Assert.Equal(4d, (double)location.Y, precision: 9);
    }

    /// <summary>Тест 7: сохранённый файл открывается заново, сущностей не стало меньше.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void SavedFile_ReopensWithoutLosingEntities(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, BuildMixedContent);

        long entitiesBefore;
        using (var original = IfcStore.Open(source.Path, IfcXySwap.Core.IfcEditorCredentials.Create()))
        {
            entitiesBefore = original.Instances.Count;
        }

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);

        Assert.Equal(schema, saved.SchemaVersion);
        Assert.True(saved.Instances.Count >= entitiesBefore,
            $"Число сущностей уменьшилось: было {entitiesBefore}, стало {saved.Instances.Count}");
        Assert.NotEmpty(saved.Instances.OfType<IIfcBuildingElementProxy>());
    }

    /// <summary>X == Y: объект обрабатывается штатно, но помечается как «без изменений».</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void EqualXy_IsProcessedAsNoChange(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewProxy(model, "Equal", TestModels.NewLocalPlacementAt(model, 5, 5, 9));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(SwapStatus.NoChange, item.Status);
        Assert.Equal(0, session.Report.WillChange);
        Assert.Equal(1, session.Report.Processable);
        Assert.True(session.Report.CanSave, "Объект обрабатывается штатно, файл должен сохраняться");

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        // Статус не должен превратиться в «Обменено»: результат совпал с исходным.
        Assert.Equal(SwapStatus.NoChange, session.Report.Items[0].Status);
        Assert.Equal(0, session.Report.Swapped);

        using var saved = OpenSaved(output);
        var coordinates = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Equal"));
        Assert.Equal(5d, coordinates.X, precision: 9);
        Assert.Equal(5d, coordinates.Y, precision: 9);
        Assert.Equal(9d, coordinates.Z);
    }

    /// <summary>Оси <c>Axis</c> и <c>RefDirection</c> после обмена остаются нетронутыми.</summary>
    [Fact]
    public void AxisAndRefDirection_AreNotModified()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var axis = TestModels.NewDirection(model, 0, 0, 1);
            var refDirection = TestModels.NewDirection(model, 0, 1, 0);
            var placement = TestModels.NewLocalPlacement(model,
                TestModels.NewAxis3D(model, TestModels.NewPoint(model, 1, 2, 3), axis, refDirection));
            TestModels.NewProxy(model, "Rotated", placement);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var product = TestModels.GetProductByName(saved, "Rotated");
        var placement3D = (IIfcAxis2Placement3D)((IIfcLocalPlacement)product.ObjectPlacement!).RelativePlacement;

        Assert.NotNull(placement3D.Axis);
        Assert.NotNull(placement3D.RefDirection);
        Assert.Equal(new[] { 0d, 0d, 1d }, placement3D.Axis!.DirectionRatios.Select(d => (double)d));
        Assert.Equal(new[] { 0d, 1d, 0d }, placement3D.RefDirection!.DirectionRatios.Select(d => (double)d));
    }

    /// <summary>
    /// Общий <c>IfcLocalPlacement</c> клонируется целиком: второй объект не двигается.
    /// </summary>
    [Fact]
    public void SharedLocalPlacement_IsCloned()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var shared = TestModels.NewLocalPlacementAt(model, 11, 22, 33);
            TestModels.NewProxy(model, "Proxy", shared);
            TestModels.NewProduct(model, "IfcWall", "Wall", shared);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        var item = Assert.Single(session.Report.Items);
        Assert.True(item.LocalPlacementCloned, "Общее размещение должно клонироваться");
        Assert.True(item.AxisPlacementCloned, "Вместе с размещением клонируется и его Axis2Placement");
        Assert.True(item.PointCloned, "И точка вставки тоже");

        using var saved = OpenSaved(output);

        var proxy = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Proxy"));
        Assert.Equal(22d, proxy.X, precision: 9);
        Assert.Equal(11d, proxy.Y, precision: 9);

        var wall = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Wall"));
        Assert.Equal(11d, wall.X, precision: 9);
        Assert.Equal(22d, wall.Y, precision: 9);
        Assert.Equal(33d, wall.Z);
    }

    /// <summary>
    /// Дочернее размещение, привязанное к размещению прокси, не должно уехать вслед за родителем:
    /// родительское размещение считается общим и клонируется.
    /// </summary>
    [Fact]
    public void PlacementUsedAsParent_IsCloned_SoChildrenStayPut()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var proxyPlacement = TestModels.NewLocalPlacementAt(model, 100, 200, 0);
            TestModels.NewProxy(model, "Proxy", proxyPlacement);

            // Стена размещена относительно размещения прокси.
            TestModels.NewProduct(model, "IfcWall", "Child",
                TestModels.NewLocalPlacementAt(model, 1, 1, 0, proxyPlacement));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        Assert.True(session.Report.Items[0].LocalPlacementCloned);

        using var saved = OpenSaved(output);

        var child = (IIfcLocalPlacement)TestModels.GetProductByName(saved, "Child").ObjectPlacement!;
        var parent = (IIfcLocalPlacement)child.PlacementRelTo!;
        var parentLocation = ((IIfcAxis2Placement3D)parent.RelativePlacement).Location;

        Assert.Equal(100d, (double)parentLocation.X, precision: 9);
        Assert.Equal(200d, (double)parentLocation.Y, precision: 9);
    }

    /// <summary>Наследники <c>IfcBuildingElementProxy</c> попадают в выборку и фиксируются в отчёте.</summary>
    [Fact]
    public void ProxyTypesAreReportedWithTheirActualIfcType()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            TestModels.NewProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal("IfcBuildingElementProxy", item.IfcType);
        Assert.Empty(session.Report.DerivedTypesFound);
    }

    /// <summary>Схемы, на которых прогоняются параметризованные тесты.</summary>
    public static TheoryData<XbimSchemaVersion> Schemas => TestModels.SupportedSchemas;

    /// <summary>Смесь случаев: обычный прокси, прокси без размещения, стена и вложенное размещение.</summary>
    private static void BuildMixedContent(IfcStore model)
    {
        TestModels.NewProxy(model, "A", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        TestModels.NewProxy(model, "B", TestModels.NewLocalPlacementAt(model, -5.5, 7.25, 0));
        TestModels.NewProxy(model, "C");
        TestModels.NewProxy(model, "D",
            TestModels.NewLocalPlacementAt(model, 4, 4, 1)); // X == Y
        TestModels.NewProduct(model, "IfcWall", "Wall", TestModels.NewLocalPlacementAt(model, 9, 9, 9));

        var storey = TestModels.NewLocalPlacementAt(model, 1000, 2000, 0);
        TestModels.NewProxy(model, "Nested", TestModels.NewLocalPlacementAt(model, 3, 8, 2, storey));
    }

    /// <summary>Собрать модель, сохранить её во временный файл и вернуть путь.</summary>
    private static TempFile BuildModel(XbimSchemaVersion schema, Action<IfcStore> build)
    {
        using var model = TestModels.CreateModel(schema);
        using (var transaction = model.BeginTransaction("build"))
        {
            build(model);
            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }

    /// <summary>Открыть сохранённый файл только на чтение.</summary>
    private static IfcStore OpenSaved(string path)
    {
        Assert.True(File.Exists(path), $"Ожидался сохранённый файл: {path}");
        return IfcStore.Open(path, IfcXySwap.Core.IfcEditorCredentials.Create());
    }
}
