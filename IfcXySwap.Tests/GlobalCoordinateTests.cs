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

        // После обмена локальная (8, 3, 2) → глобальная (1000 - 3, 2000 + 8, 2).
        var after = item.GlobalAfter!.Value;
        Assert.Equal(997d, after.X, precision: 9);
        Assert.Equal(2008d, after.Y, precision: 9);
        Assert.Equal(2d, after.Z, precision: 9);

        // Именно это ТЗ требует показать пользователю: простой перестановкой здесь не обошлось.
        Assert.NotEqual(before.Y, after.X, precision: 6);
        Assert.Contains("глобальные X/Y после обмена не являются простой перестановкой", item.Note);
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

    /// <summary>Без вложенности глобальные координаты совпадают с локальными и меняются перестановкой.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void FlatPlacement_GlobalEqualsLocal(XbimSchemaVersion schema)
    {
        using var source = Build(schema, model =>
            TestModels.NewProxy(model, "Flat", TestModels.NewLocalPlacementAt(model, 12, 34, 56)));

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(new GlobalCoordinates(12, 34, 56), item.GlobalBefore);
        Assert.Equal(new GlobalCoordinates(34, 12, 56), item.GlobalAfter);
        Assert.DoesNotContain("простой перестановкой", item.Note);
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
            TestModels.NewProxy(model, "Cyclic", TestModels.NewLocalPlacementAt(model, 5, 6, 0, first));
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(SwapStatus.Ready, item.Status);
        Assert.NotNull(item.GlobalBefore);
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

        TestModels.NewProxy(model, "Nested", TestModels.NewLocalPlacementAt(model, 3, 8, 2, storey));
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
