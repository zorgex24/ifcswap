using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;

namespace IfcXySwap.Tests;

/// <summary>
/// Преобразование группы соприкасающихся объектов как одного тела.
/// </summary>
/// <remarks>
/// Задача из <c>Docs/Sample2.ifc</c>: отрезки трубы стоят встык, образуя линию. Поворот
/// каждого отрезка вокруг собственного центра сохраняет расстояния между ними, но
/// раскладку при этом зеркалит — тела повёрнуты в одну сторону, а цепочка развёрнута в
/// другую, и линия ломается. Поэтому проверяется не расстояние между объектами (зеркало
/// его не меняет) и не общий габарит (он симметричен), а направление цепочки.
/// </remarks>
public sealed class GroupTransformTests
{
    /// <summary>Единичные кубы стоят встык по X, каждый следующий поднят по Y — цепочка не осевая.</summary>
    private const double Step = 1d;
    private const double Rise = 0.25d;

    /// <summary>Соприкасающиеся объекты собираются в одну группу, удалённые — в свои.</summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void TouchingProxies_FormSingleGroup_AndDistantOnesStayApart(XbimSchemaVersion schema)
    {
        using var source = BuildChain(schema);
        using var session = IfcSwapSession.Open(source.Path);

        var chain = session.Report.Groups.Single(g => g.Size == 3);
        var lonely = session.Report.Groups.Single(g => g.IsSingle);

        Assert.Equal(4, session.Report.ProxiesFound);
        Assert.Equal(2, session.Report.Groups.Count);
        Assert.Equal(1, session.Report.MultiMemberGroups);
        Assert.Equal(3, session.Report.GroupedProxies);

        // Крайние кубы цепочки друг друга не касаются — их связал средний.
        Assert.Equal(3, chain.MemberLabels.Count);
        Assert.Single(lonely.MemberLabels);

        // Центр группы — середина общего габарита, а не центр какого-то из объектов.
        Assert.Equal(Step, chain.Center.X, precision: 6);
        Assert.Equal(Rise, chain.Center.Y, precision: 6);
    }

    /// <summary>
    /// Правка группой поворачивает цепочку, поэлементная — зеркалит её.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void GroupScope_RotatesArrangement_WhileElementScopeMirrorsIt(XbimSchemaVersion schema)
    {
        // Вектор от первого куба к третьему до правки: (2·Step; 2·Rise).
        var before = (X: 2 * Step, Y: 2 * Rise);

        var grouped = ChainVectorAfterSwap(schema, TransformScope.Group);
        var perElement = ChainVectorAfterSwap(schema, TransformScope.Element);

        // Поворот на 90° против часовой: (x; y) → (−y; x). Тела и раскладка развёрнуты согласованно.
        Assert.Equal(-before.Y, grouped.X, precision: 6);
        Assert.Equal(before.X, grouped.Y, precision: 6);

        // Поэлементно центры проходят обмен X/Y — это отражение, у цепочки меняется знак X.
        Assert.Equal(before.Y, perElement.X, precision: 6);
        Assert.Equal(before.X, perElement.Y, precision: 6);

        // Именно этим режимы и различаются: у отражения обратный знак поперёк цепочки.
        Assert.NotEqual(grouped.X, perElement.X, precision: 6);
    }

    /// <summary>
    /// Расстояния внутри группы сохраняются: группа переносится как жёсткое тело.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void GroupScope_KeepsDistancesInsideGroup(XbimSchemaVersion schema)
    {
        using var source = BuildChain(schema);
        var output = source.Sibling("out.ifc");

        Dictionary<string, GlobalCoordinates> before;
        using (var session = IfcSwapSession.Open(source.Path))
        {
            before = CentersByName(session);
            session.ApplyAndSave(output, scope: TransformScope.Group);
        }

        using var saved = IfcSwapSession.Open(output);
        var after = CentersByName(saved);

        foreach (var (first, second) in new[] { ("A", "B"), ("B", "C"), ("A", "C") })
            Assert.Equal(Distance(before[first], before[second]), Distance(after[first], after[second]), precision: 6);
    }

    /// <summary>
    /// Объект, ни с чем не соприкасающийся, преобразуется одинаково в обоих режимах:
    /// группа из одного объекта поворачивается вокруг собственного центра.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void LoneProxy_IsTransformedIdenticallyInBothScopes(XbimSchemaVersion schema)
    {
        using var source = BuildChain(schema);
        using var session = IfcSwapSession.Open(source.Path);

        var lonely = session.Report.Items.Single(i => i.Name == "Far");

        var grouped = PlacementPlanner.Plan(lonely, TransformMode.SwapCentersRotateShape,
            RotationDirection.CounterClockwise, TransformScope.Group);
        var perElement = PlacementPlanner.Plan(lonely, TransformMode.SwapCentersRotateShape,
            RotationDirection.CounterClockwise, TransformScope.Element);

        Assert.NotNull(grouped);
        Assert.Equal(perElement!.Value.Location, grouped!.Value.Location);
        Assert.Equal(perElement.Value.GlobalCenter, grouped.Value.GlobalCenter);
    }

    /// <summary>Больший допуск объединяет и разнесённые объекты — порог задаётся при открытии.</summary>
    [Fact]
    public void LargerTolerance_MergesSeparatedProxies()
    {
        using var source = BuildChain(XbimSchemaVersion.Ifc4);

        using var strict = IfcSwapSession.Open(source.Path);
        using var loose = IfcSwapSession.Open(source.Path, groupTolerance: 1000d);

        Assert.Equal(2, strict.Report.Groups.Count);
        Assert.Single(loose.Report.Groups);
        Assert.Equal(4, loose.Report.Groups.Single().Size);
    }

    public static TheoryData<XbimSchemaVersion> Schemas => TestModels.SupportedSchemas;

    /// <summary>Вектор от первого куба цепочки к третьему после правки в заданном режиме.</summary>
    private static (double X, double Y) ChainVectorAfterSwap(XbimSchemaVersion schema, TransformScope scope)
    {
        using var source = BuildChain(schema);
        var output = source.Sibling($"out-{scope}.ifc");

        using (var session = IfcSwapSession.Open(source.Path))
            session.ApplyAndSave(output, scope: scope);

        using var saved = IfcSwapSession.Open(output);
        var centers = CentersByName(saved);
        return (centers["C"].X - centers["A"].X, centers["C"].Y - centers["A"].Y);
    }

    private static Dictionary<string, GlobalCoordinates> CentersByName(IfcSwapSession session) =>
        session.Report.Items
            .Where(i => i.Name is not null && i.Center is not null)
            .ToDictionary(i => i.Name!, i => i.Center!.Value);

    private static double Distance(GlobalCoordinates first, GlobalCoordinates second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        var dz = first.Z - second.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// Три единичных куба встык по X со сдвигом по Y плюс один удалённый.
    /// Сдвиг обязателен: у цепочки строго вдоль оси поворот и отражение совпадают.
    /// </summary>
    private static TempFile BuildChain(XbimSchemaVersion schema)
    {
        using var model = TestModels.CreateModel(schema);
        using (var transaction = model.BeginTransaction("build"))
        {
            TestModels.NewBoxProxy(model, "A", TestModels.NewLocalPlacementAt(model, 0, 0, 0));
            TestModels.NewBoxProxy(model, "B", TestModels.NewLocalPlacementAt(model, Step, Rise, 0));
            TestModels.NewBoxProxy(model, "C", TestModels.NewLocalPlacementAt(model, 2 * Step, 2 * Rise, 0));
            TestModels.NewBoxProxy(model, "Far", TestModels.NewLocalPlacementAt(model, 100, 100, 0));
            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }
}
