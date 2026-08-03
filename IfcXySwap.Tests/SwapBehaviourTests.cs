using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using XbimPlacementExtensions = Xbim.Ifc.Extensions.IfcPlacementExtensions;

namespace IfcXySwap.Tests;

/// <summary>
/// Поведение правки размещений на синтетических моделях.
/// </summary>
/// <remarks>
/// Алгоритм — из второго задания: объект поворачивается вокруг собственного геометрического
/// центра, а центр переносится в точку с обменянными X и Y. Если геометрия объекта симметрична
/// относительно точки вставки, новая точка вставки совпадает с простым обменом X/Y — этим
/// пользуются проверки координат ниже.
/// </remarks>
public sealed class SwapBehaviourTests
{
    /// <summary>Простое размещение: точка вставки обменена, Z сохранён, поворот записан явно.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void SimpleLocalPlacement_SwapsInsertionPoint_AndWritesRotation(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 10, 20, 30));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        Assert.Equal(1, session.Report.ProxiesFound);
        Assert.Equal(1, session.Report.WillChange);

        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var product = TestModels.GetProductByName(saved, "Proxy");
        var coordinates = TestModels.GetPlacementCoordinates(product);

        Assert.Equal(20d, coordinates.X, precision: 9);
        Assert.Equal(10d, coordinates.Y, precision: 9);
        Assert.Equal(30d, coordinates.Z);

        // Тест 4 из раздела 7: RefDirection в исходнике не было — теперь оно создано явно,
        // иначе поворот в файл не попадёт.
        var placement = Placement3D(product);
        Assert.NotNull(placement.RefDirection);
        Assert.Equal([0d, 1d, 0d], Ratios(placement.RefDirection!));
    }

    /// <summary>
    /// Записанный поворот читается сторонними программами: <c>Axis</c> и <c>RefDirection</c>
    /// стоят в паре, как требует правило WR5 у <c>IfcAxis2Placement3D</c>.
    /// </summary>
    /// <remarks>
    /// Регрессия: раньше записывался один <c>RefDirection</c>, потому что ось Z оставалась
    /// значением по умолчанию. Такая пара недопустима по схеме, и разбор в xBIM
    /// (<c>IfcPlacementExtensions.ToMatrix3D</c>) молча возвращал единичный поворот — объект
    /// уезжал на весь перенос размещения, не повернувшись. Поэтому проверяется не только
    /// наличие обеих осей, но и то, как файл прочитает сам xBIM.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void WrittenRotation_KeepsAxisAndRefDirectionTogether(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 10, 20, 30));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);
        var product = TestModels.GetProductByName(saved, "Proxy");
        var placement = Placement3D(product);

        Assert.NotNull(placement.Axis);
        Assert.NotNull(placement.RefDirection);
        Assert.Equal([0d, 0d, 1d], Ratios(placement.Axis!));

        // Ни одно размещение в файле не должно остаться с половиной пары.
        Assert.DoesNotContain(
            saved.Instances.OfType<IIfcAxis2Placement3D>(),
            p => (p.Axis is null) != (p.RefDirection is null));

        // Поворот на 90° против часовой: ось X объекта смотрит в +Y.
        var matrix = XbimPlacementExtensions.ToMatrix3D(product.ObjectPlacement!);
        Assert.Equal(0d, matrix.M11, precision: 9);
        Assert.Equal(1d, matrix.M12, precision: 9);
    }

    /// <summary>
    /// Точка вставки, общая с объектом другого типа — создаётся новая точка,
    /// чужой объект остаётся на месте.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void SharedCartesianPoint_ClonesPoint_AndLeavesOtherObjectInPlace(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            var sharedPoint = TestModels.NewPoint(model, 10, 20, 30);

            var proxy = TestModels.NewProxy(model, "Proxy",
                TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(model, sharedPoint)));
            TestModels.AttachBox(model, proxy);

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
            var proxy = TestModels.NewProxy(model, "Proxy",
                TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(model, sharedPoint)));
            TestModels.AttachBox(model, proxy);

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

    /// <summary>
    /// Общее направление оси не мутируется: <c>IfcDirection</c> в файлах переиспользуется,
    /// и правка на месте развернула бы чужой объект.
    /// </summary>
    [Fact]
    public void SharedDirection_IsCloned_AndOtherObjectKeepsItsAxes()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var sharedRefDirection = TestModels.NewDirection(model, 0, 1, 0);

            var proxy = TestModels.NewProxy(model, "Proxy", TestModels.NewLocalPlacement(model,
                TestModels.NewAxis3D(model, TestModels.NewPoint(model, 1, 2, 3), refDirection: sharedRefDirection)));
            TestModels.AttachBox(model, proxy);

            TestModels.NewProduct(model, "IfcWall", "Wall", TestModels.NewLocalPlacement(model,
                TestModels.NewAxis3D(model, TestModels.NewPoint(model, 8, 9, 0), refDirection: sharedRefDirection)));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        using var saved = OpenSaved(output);

        var wall = Placement3D(TestModels.GetProductByName(saved, "Wall"));
        Assert.Equal([0d, 1d, 0d], Ratios(wall.RefDirection!));

        // Тест 3 из раздела 7: исходное направление (0,1,0) развернулось на 90° против часовой.
        var proxy = Placement3D(TestModels.GetProductByName(saved, "Proxy"));
        Assert.Equal([-1d, 0d, 0d], Ratios(proxy.RefDirection!));
    }

    /// <summary>У прокси нет <c>ObjectPlacement</c> — объект пропускается без исключения.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void ProxyWithoutPlacement_IsSkipped(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewBoxProxy(model, "NoPlacement");
            TestModels.NewBoxProxy(model, "Placed", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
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

    /// <summary>
    /// Без представления геометрический центр считать не по чему — объект пропускается
    /// со статусом <c>NoGeometry</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void ProxyWithoutGeometry_IsSkippedWithNoGeometryStatus(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewProxy(model, "NoGeometry", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
            TestModels.NewBoxProxy(model, "WithGeometry", TestModels.NewLocalPlacementAt(model, 4, 5, 6));
        });

        using var session = IfcSwapSession.Open(source.Path);

        var skipped = session.Report.Items.Single(i => i.Name == "NoGeometry");
        Assert.Equal(SwapStatus.NoGeometry, skipped.Status);
        Assert.Contains("нет представления", skipped.Note);
        Assert.Equal(1, session.Report.WillChange);
    }

    /// <summary>
    /// Тест 9 из раздела 7: неразобранный тип геометрии даёт статус <c>GeometryNotSupported</c>
    /// с именем типа, приложение не падает.
    /// </summary>
    [Fact]
    public void UnsupportedGeometry_IsSkippedWithTypeNameInNote()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var sphere = TestModels.New(model, "IfcSphere");
            sphere.Radius = 1;
            sphere.Position = TestModels.NewAxis3D(model, TestModels.NewPoint(model, 0, 0, 0));

            var proxy = TestModels.NewProxy(model, "Sphere", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
            proxy.Representation = TestModels.NewShape(model, "Body", "CSG", sphere);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(SwapStatus.GeometryNotSupported, item.Status);
        Assert.Contains("IfcSphere", item.Note);
        Assert.False(session.Report.CanSave);
    }

    /// <summary>В файле нет прокси — отчёт пуст, выходной файл не создаётся.</summary>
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
            TestModels.NewBoxProxy(model, "NoPlacement");
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        Assert.Equal(1, session.Report.ProxiesFound);
        Assert.False(session.Report.CanSave);
        Assert.Contains("ни один не может быть обработан", session.Report.BlockingReason);

        Assert.Throws<InvalidOperationException>(() => session.ApplyAndSave(output));
        Assert.False(File.Exists(output));
    }

    /// <summary>Одна и та же модель в Ifc2x3 и Ifc4 даёт одинаковый результат.</summary>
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

    /// <summary><c>IfcAxis2Placement2D</c> обрабатывается, третья координата не появляется.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void Axis2Placement2D_IsTransformed_WithoutGainingZ(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            var placement = TestModels.NewLocalPlacement(model,
                TestModels.NewAxis2D(model, TestModels.NewPoint(model, 4, 7)));
            var proxy = TestModels.NewProxy(model, "Flat", placement);
            TestModels.AttachBox(model, proxy, -0.5, -0.5, 0, 0.5, 0.5, 0);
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
        var placement2D = (IIfcAxis2Placement2D)((IIfcLocalPlacement)product.ObjectPlacement!).RelativePlacement;

        Assert.Equal(2, placement2D.Location.Coordinates.Count);
        Assert.Equal(7d, (double)placement2D.Location.X, precision: 9);
        Assert.Equal(4d, (double)placement2D.Location.Y, precision: 9);

        // Направление у двумерного размещения тоже двумерное — Z не появляется.
        Assert.NotNull(placement2D.RefDirection);
        Assert.Equal(2, placement2D.RefDirection!.DirectionRatios.Count);
        Assert.Equal([0d, 1d], Ratios(placement2D.RefDirection!));
    }

    /// <summary>Сохранённый файл открывается заново, сущностей не стало меньше.</summary>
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

    /// <summary>
    /// X == Y: точка вставки остаётся на месте, но объект всё равно разворачивается —
    /// поворот теперь часть правки, а не побочный эффект обмена координат.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void EqualXy_KeepsInsertionPoint_ButStillRotates(XbimSchemaVersion schema)
    {
        using var source = BuildModel(schema, model =>
        {
            TestModels.NewBoxProxy(model, "Equal", TestModels.NewLocalPlacementAt(model, 5, 5, 9));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(SwapStatus.Ready, item.Status);
        Assert.Equal(1, session.Report.WillChange);

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        Assert.Equal(SwapStatus.Swapped, session.Report.Items[0].Status);

        using var saved = OpenSaved(output);
        var product = TestModels.GetProductByName(saved, "Equal");
        var coordinates = TestModels.GetPlacementCoordinates(product);

        Assert.Equal(5d, coordinates.X, precision: 9);
        Assert.Equal(5d, coordinates.Y, precision: 9);
        Assert.Equal(9d, coordinates.Z);
        Assert.Equal([0d, 1d, 0d], Ratios(Placement3D(product).RefDirection!));
    }

    /// <summary>
    /// Тест 5 из раздела 7: объект внутри повёрнутого этажа — проверяется именно глобальный
    /// результат, а не локальные координаты.
    /// </summary>
    [Theory]
    [InlineData(30d)]
    [InlineData(-17.5d)]
    public void NestedInRotatedStorey_GlobalCenterIsSwapped(double degrees)
    {
        var radians = degrees * Math.PI / 180d;

        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var storey = TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(
                model,
                TestModels.NewPoint(model, 1000, 2000, 5),
                TestModels.NewDirection(model, 0, 0, 1),
                TestModels.NewDirection(model, Math.Cos(radians), Math.Sin(radians), 0)));

            var proxy = TestModels.NewProxy(model, "Nested", TestModels.NewLocalPlacementAt(model, 3, 8, 2, storey));
            TestModels.AttachBox(model, proxy, 1.5, -0.5, -0.5, 2.5, 0.5, 0.5);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var before = Assert.Single(session.Report.Items).Center!.Value;

        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        // Центр после правки обязан быть ровно (C.Y, C.X, C.Z) — это и есть смысл режима.
        var after = session.Report.Items[0].CenterAfter!.Value;
        Assert.Equal(before.Y, after.X, precision: 6);
        Assert.Equal(before.X, after.Y, precision: 6);
        Assert.Equal(before.Z, after.Z, precision: 6);

        // И то же самое, если пересчитать центр по сохранённому файлу.
        using var saved = OpenSaved(output);
        using var reopened = IfcSwapSession.Open(output);
        var recalculated = Assert.Single(reopened.Report.Items).Center!.Value;

        Assert.Equal(after.X, recalculated.X, precision: 6);
        Assert.Equal(after.Y, recalculated.Y, precision: 6);
        Assert.Equal(after.Z, recalculated.Z, precision: 6);
    }

    /// <summary>
    /// Тест 6 из раздела 7: общий <c>IfcAxis2Placement3D</c> клонируется для каждого объекта,
    /// правка первого не двигает второй.
    /// </summary>
    [Fact]
    public void SharedAxis2Placement_IsClonedPerObject()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            var sharedAxis = TestModels.NewAxis3D(model, TestModels.NewPoint(model, 1, 2, 0));

            var first = TestModels.NewLocalPlacementAt(model, 100, 0, 0);
            var second = TestModels.NewLocalPlacementAt(model, 0, 300, 0);

            TestModels.AttachBox(model, TestModels.NewProxy(model, "A",
                TestModels.NewLocalPlacement(model, sharedAxis, first)));
            TestModels.AttachBox(model, TestModels.NewProxy(model, "B",
                TestModels.NewLocalPlacement(model, sharedAxis, second)));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");
        session.ApplyAndSave(output);

        Assert.All(session.Report.Items, item => Assert.True(item.AxisPlacementCloned));

        using var saved = OpenSaved(output);

        // A: глобальный центр (101, 2, 0) → (2, 101, 0), локально минус родитель (100, 0, 0).
        var a = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "A"));
        Assert.Equal(-98d, a.X, precision: 6);
        Assert.Equal(101d, a.Y, precision: 6);

        // B: глобальный центр (1, 302, 0) → (302, 1, 0), локально минус родитель (0, 300, 0).
        var b = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "B"));
        Assert.Equal(302d, b.X, precision: 6);
        Assert.Equal(-299d, b.Y, precision: 6);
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
            TestModels.NewBoxProxy(model, "Proxy", shared);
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
            TestModels.NewBoxProxy(model, "Proxy", proxyPlacement);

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

    /// <summary>
    /// Тест 8 из раздела 7, часть первая: поворот вокруг начала координат записывается,
    /// и центр оказывается ровно там, куда его переводит матрица режима.
    /// </summary>
    [Theory]
    [InlineData(RotationDirection.CounterClockwise, -20d, 10d)]
    [InlineData(RotationDirection.Clockwise, 20d, -10d)]
    public void RotateAboutOriginMode_MovesCenterAroundGlobalZero(
        RotationDirection direction, double expectedX, double expectedY)
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 10, 20, 5));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        session.ApplyAndSave(output, TransformMode.RotateAboutOrigin, direction);

        var item = Assert.Single(session.Report.Items);
        Assert.Equal(SwapStatus.Swapped, item.Status);
        Assert.Equal(expectedX, item.CenterAfter!.Value.X, precision: 6);
        Assert.Equal(expectedY, item.CenterAfter!.Value.Y, precision: 6);
        Assert.Equal(5d, item.CenterAfter!.Value.Z, precision: 6);

        // Тот же результат виден и в пересчитанном по сохранённому файлу центре.
        using var reopened = IfcSwapSession.Open(output);
        var recalculated = Assert.Single(reopened.Report.Items).Center!.Value;
        Assert.Equal(expectedX, recalculated.X, precision: 6);
        Assert.Equal(expectedY, recalculated.Y, precision: 6);
    }

    /// <summary>
    /// Тест 8, часть вторая: отражение относительно диагонали в размещение не записывается.
    /// </summary>
    /// <remarks>
    /// В <c>IfcAxis2Placement</c> ось Y выводится как Z × X, то есть тройка осей всегда правая,
    /// а у отражения определитель −1. Записать «ближайший» поворот значило бы отдать
    /// правдоподобный, но неверный файл, поэтому объект помечается ошибкой с объяснением.
    /// </remarks>
    [Fact]
    public void MirrorDiagonalMode_IsRefusedWithExplanation()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 10, 20, 0));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var output = source.Sibling("out.ifc");

        session.ApplyAndSave(output, TransformMode.MirrorDiagonal);

        var item = Assert.Single(session.Report.Items);
        Assert.Equal(SwapStatus.Failed, item.Status);
        Assert.Contains("Отражение нельзя записать", item.Note);
        Assert.Equal(0, session.Report.Swapped);

        // Размещение осталось нетронутым — неверных чисел в файл не попало.
        using var saved = OpenSaved(output);
        var coordinates = TestModels.GetPlacementCoordinates(TestModels.GetProductByName(saved, "Proxy"));
        Assert.Equal(10d, coordinates.X, precision: 9);
        Assert.Equal(20d, coordinates.Y, precision: 9);
    }

    /// <summary>Наследники <c>IfcBuildingElementProxy</c> попадают в выборку и фиксируются в отчёте.</summary>
    [Fact]
    public void ProxyTypesAreReportedWithTheirActualIfcType()
    {
        using var source = BuildModel(XbimSchemaVersion.Ifc4, model =>
        {
            TestModels.NewBoxProxy(model, "Proxy", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal("IfcBuildingElementProxy", item.IfcType);
        Assert.Empty(session.Report.DerivedTypesFound);
    }

    /// <summary>Схемы, на которых прогоняются параметризованные тесты.</summary>
    public static TheoryData<XbimSchemaVersion> Schemas => TestModels.SupportedSchemas;

    /// <summary>Смесь случаев: обычные прокси, прокси без размещения, стена и вложенное размещение.</summary>
    private static void BuildMixedContent(IfcStore model)
    {
        TestModels.NewBoxProxy(model, "A", TestModels.NewLocalPlacementAt(model, 1, 2, 3));
        TestModels.NewBoxProxy(model, "B", TestModels.NewLocalPlacementAt(model, -5.5, 7.25, 0));
        TestModels.NewBoxProxy(model, "C");
        TestModels.NewBoxProxy(model, "D", TestModels.NewLocalPlacementAt(model, 4, 4, 1)); // X == Y
        TestModels.NewProduct(model, "IfcWall", "Wall", TestModels.NewLocalPlacementAt(model, 9, 9, 9));

        var storey = TestModels.NewLocalPlacementAt(model, 1000, 2000, 0);
        TestModels.NewBoxProxy(model, "Nested", TestModels.NewLocalPlacementAt(model, 3, 8, 2, storey));
    }

    private static IIfcAxis2Placement3D Placement3D(IIfcProduct product) =>
        (IIfcAxis2Placement3D)((IIfcLocalPlacement)product.ObjectPlacement!).RelativePlacement;

    private static double[] Ratios(IIfcDirection direction) =>
        direction.DirectionRatios.Select(r => Math.Round((double)r, 9)).ToArray();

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
