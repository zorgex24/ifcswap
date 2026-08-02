using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using XbimPlacementExtensions = Xbim.Ifc.Extensions.IfcPlacementExtensions;

namespace IfcXySwap.Tests;

/// <summary>
/// Проверка пересчёта локальных координат в глобальные по цепочке <c>PlacementRelTo</c>.
/// </summary>
/// <remarks>
/// Здесь же фиксируется порядок перемножения матриц: ошибка в нём даёт правдоподобные,
/// но неверные числа, поэтому результат сверяется и с ручным расчётом,
/// и с собственной реализацией xBIM.
/// </remarks>
public sealed class GlobalCoordinateTests
{
    /// <summary>
    /// Родитель повёрнут на 90° вокруг Z и смещён. Обмен локальных X/Y даёт глобальные координаты,
    /// которые не являются перестановкой исходных глобальных.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void NestedRotatedPlacement_GlobalCoordinatesAreAccumulatedAlongChain(XbimSchemaVersion schema)
    {
        using var source = BuildRotatedNesting(schema);
        using var session = IfcSwapSession.Open(source.Path);

        var item = Assert.Single(session.Report.Items);

        Assert.Equal(3d, item.X);
        Assert.Equal(8d, item.Y);
        Assert.Equal(2d, item.Z);
        Assert.True(item.HasParentPlacement);

        // Родитель: начало (1000, 2000, 0), локальная ось X направлена вдоль глобальной +Y.
        // Значит локальная (3, 8, 2) → глобальная (1000 - 8, 2000 + 3, 2).
        var before = Assert.NotNull(item.GlobalBefore) is var _ ? item.GlobalBefore!.Value : default;
        Assert.Equal(992d, before.X, precision: 9);
        Assert.Equal(2003d, before.Y, precision: 9);
        Assert.Equal(2d, before.Z, precision: 9);

        // Геометрия центрирована в точке вставки, поэтому центр совпадает с ней,
        // а правка переносит его в точку с обменянными глобальными X и Y.
        Assert.Equal(before, item.Center);

        var plan = PlacementPlanner.Plan(item, TransformMode.SwapCentersRotateShape)!.Value;
        Assert.Equal(2003d, plan.GlobalCenter.X, precision: 6);
        Assert.Equal(992d, plan.GlobalCenter.Y, precision: 6);
        Assert.Equal(2d, plan.GlobalCenter.Z, precision: 6);

        // Локальные координаты при этом простой перестановкой не описываются:
        // родитель повёрнут, и новое размещение считается через матрицу.
        Assert.NotEqual(item.Y!.Value, plan.Location.X, precision: 6);
    }

    /// <summary>
    /// Наш расчёт глобальных координат совпадает с полной матрицей размещения,
    /// которую строит сам xBIM, — порядок перемножения матриц выбран верно.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void GlobalBefore_MatchesXbimOwnPlacementMatrix(XbimSchemaVersion schema)
    {
        using var source = BuildRotatedNesting(schema);
        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        using var model = IfcStore.Open(source.Path, IfcXySwap.Core.IfcEditorCredentials.Create());
        var proxy = model.Instances.OfType<IIfcBuildingElementProxy>().Single();
        var chain = XbimPlacementExtensions.ToMatrix3D(proxy.ObjectPlacement!);

        var before = item.GlobalBefore!.Value;
        Assert.Equal(chain.OffsetX, before.X, precision: 9);
        Assert.Equal(chain.OffsetY, before.Y, precision: 9);
        Assert.Equal(chain.OffsetZ, before.Z, precision: 9);
    }

    /// <summary>Без вложенности глобальные координаты совпадают с локальными.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void FlatPlacement_GlobalEqualsLocal(XbimSchemaVersion schema)
    {
        using var source = Build(schema, model =>
            TestModels.NewBoxProxy(model, "Flat", TestModels.NewLocalPlacementAt(model, 12, 34, 56)));

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(new GlobalCoordinates(12, 34, 56), item.GlobalBefore);
        Assert.Equal(new GlobalCoordinates(12, 34, 56), item.Center);

        // Размещение в корне модели: новая точка вставки — простая перестановка X и Y.
        var plan = PlacementPlanner.Plan(item, TransformMode.SwapCentersRotateShape)!.Value;
        Assert.Equal(new GlobalCoordinates(34, 12, 56), plan.Location);
        Assert.Equal(new GlobalCoordinates(34, 12, 56), plan.GlobalLocation);
    }

    /// <summary>Зацикленная цепочка <c>PlacementRelTo</c> не приводит к зависанию или переполнению стека.</summary>
    [Fact]
    public void CyclicPlacementChain_DoesNotHang()
    {
        using var source = Build(XbimSchemaVersion.Ifc4, model =>
        {
            var first = TestModels.NewLocalPlacementAt(model, 1, 2, 0);
            var second = TestModels.NewLocalPlacementAt(model, 3, 4, 0, first);
            first.PlacementRelTo = second; // цикл
            TestModels.NewBoxProxy(model, "Cyclic", TestModels.NewLocalPlacementAt(model, 5, 6, 0, first));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(SwapStatus.Ready, item.Status);
        Assert.NotNull(item.GlobalBefore);
    }

    /// <summary>
    /// Двумерное родительское размещение без <c>RefDirection</c> не превращает глобальные
    /// координаты в «не число».
    /// </summary>
    /// <remarks>
    /// <c>ToMatrix3D</c> из Xbim.Essentials 6.1.605 возвращает для такого размещения NaN
    /// в переносе по Z: у двумерной точки нет третьей координаты. Дальше NaN расползся бы
    /// по всей цепочке. <c>PlacementMath</c> поэтому собирает матрицы сам.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void Parent2DPlacementWithoutRefDirection_DoesNotProduceNaN(XbimSchemaVersion schema)
    {
        using var source = Build(schema, model =>
        {
            var parent = TestModels.NewLocalPlacement(model, TestModels.NewAxis2D(
                model, TestModels.NewPoint(model, 10, 20)));

            TestModels.NewBoxProxy(model, "Under2DParent", TestModels.NewLocalPlacementAt(model, 1, 2, 3, parent));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        var before = item.GlobalBefore!.Value;
        Assert.Equal(11d, before.X, precision: 9);
        Assert.Equal(22d, before.Y, precision: 9);
        Assert.Equal(3d, before.Z, precision: 9);

        var plan = PlacementPlanner.Plan(item, TransformMode.SwapCentersRotateShape)!.Value;
        Assert.False(double.IsNaN(plan.Location.X) || double.IsNaN(plan.Location.Y) || double.IsNaN(plan.Location.Z));
        Assert.Equal(22d, plan.GlobalCenter.X, precision: 6);
        Assert.Equal(11d, plan.GlobalCenter.Y, precision: 6);
        Assert.Equal(3d, plan.GlobalCenter.Z, precision: 6);
    }

    /// <summary>Схемы, на которых прогоняются параметризованные тесты.</summary>
    public static TheoryData<XbimSchemaVersion> Schemas => TestModels.SupportedSchemas;

    /// <summary>Прокси внутри родительского размещения, повёрнутого на 90° вокруг Z.</summary>
    private static TempFile BuildRotatedNesting(XbimSchemaVersion schema) => Build(schema, model =>
    {
        var storey = TestModels.NewLocalPlacement(model, TestModels.NewAxis3D(
            model,
            TestModels.NewPoint(model, 1000, 2000, 0),
            TestModels.NewDirection(model, 0, 0, 1),
            TestModels.NewDirection(model, 0, 1, 0)));

        TestModels.NewBoxProxy(model, "Nested", TestModels.NewLocalPlacementAt(model, 3, 8, 2, storey));
    });

    private static TempFile Build(XbimSchemaVersion schema, Action<IfcStore> build)
    {
        using var model = TestModels.CreateModel(schema);
        using (var transaction = model.BeginTransaction("build"))
        {
            build(model);
            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }
}
