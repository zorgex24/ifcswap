using IfcXySwap.App.ViewModels;
using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;

namespace IfcXySwap.Tests;

/// <summary>
/// Этап 1 второго задания: геометрические центры считаются и показываются, но ничего не правят.
/// </summary>
/// <remarks>
/// Центр — это центр локального AABB представления, переведённый в глобальные координаты
/// полной матрицей размещения. Ошибка здесь даёт правдоподобные, но неверные числа,
/// поэтому проверяются и смещённая геометрия, и повёрнутый родитель.
/// </remarks>
public sealed class CenterTests
{
    /// <summary>Куб с центром в локальном нуле: центр объекта равен точке вставки.</summary>
    [Fact]
    public void CubeAroundLocalOrigin_CenterEqualsPlacement()
    {
        using var source = Build(model =>
            TestGeometry.NewBoxProxy(model, "Cube", TestGeometry.PlacementAt(model, 10, 20, 0),
                -0.5, -0.5, -0.5, 0.5, 0.5, 0.5));

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Equal(new GlobalCoordinates(10, 20, 0), Round(item.Center));
        Assert.Equal(new GlobalCoordinates(20, 10, 0), Round(CenterTransform.Apply(item.Center!.Value, TransformMode.SwapCentersRotateShape)));
        Assert.Equal(0, item.CenterOffset!.Value, 6);
        Assert.Equal(BoundsSource.Body, item.BoundsSource);
    }

    /// <summary>
    /// Геометрия смещена от точки вставки: центр считается по геометрии, а не по <c>Location</c>.
    /// Это тот случай, ради которого первое задание и переделывалось.
    /// </summary>
    [Fact]
    public void GeometryOffsetFromPlacement_CenterFollowsGeometry()
    {
        using var source = Build(model =>
            TestGeometry.NewBoxProxy(model, "Offset", TestGeometry.PlacementAt(model, 10, 20, 0),
                4.5, -0.5, -0.5, 5.5, 0.5, 0.5));

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        // Центр до: (10 + 5, 20, 0); после обмена координат центра: (20, 15, 0).
        Assert.Equal(new GlobalCoordinates(15, 20, 0), Round(item.Center));
        Assert.Equal(new GlobalCoordinates(20, 15, 0), Round(CenterTransform.Apply(item.Center!.Value, TransformMode.SwapCentersRotateShape)));

        // Точка вставки центру не равна — и остаётся нетронутой: этап 1 ничего не правит.
        Assert.Equal(10d, item.X);
        Assert.Equal(20d, item.Y);
        Assert.Equal(5, item.CenterOffset!.Value, 6);
        Assert.Equal(new GlobalCoordinates(5, 0, 0), Round(item.LocalCenter));
    }

    /// <summary>Центр накапливается по всей цепочке размещений, включая повёрнутого родителя.</summary>
    [Fact]
    public void RotatedParentPlacement_CenterIsAccumulatedAlongChain()
    {
        using var source = Build(model =>
        {
            // Этаж: начало (1000, 2000, 0), локальная ось X направлена вдоль глобальной +Y.
            var storey = TestGeometry.PlacementRotated(model, 1000, 2000, 0, 0, 1);
            TestGeometry.NewBoxProxy(model, "Nested", TestGeometry.PlacementAt(model, 3, 8, 2, storey),
                -0.5, -0.5, -0.5, 0.5, 0.5, 0.5);
        });

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        // Локальная (3, 8, 2) в повёрнутой системе → глобальная (1000 − 8, 2000 + 3, 2).
        Assert.Equal(new GlobalCoordinates(992, 2003, 2), Round(item.Center));
        Assert.Equal(item.GlobalBefore, item.Center);
    }

    /// <summary>
    /// Без геометрии центра нет — а значит, нет и правки: объект получает статус
    /// <c>NoGeometry</c> и до записи не доходит.
    /// </summary>
    [Fact]
    public void ProxyWithoutGeometry_HasNoCenterAndIsNotProcessed()
    {
        using var source = Build(model =>
            TestGeometry.NewProxy(model, "NoGeometry", TestGeometry.PlacementAt(model, 1, 2, 3)));

        using var session = IfcSwapSession.Open(source.Path);
        var item = Assert.Single(session.Report.Items);

        Assert.Null(item.Center);
        Assert.Null(item.CenterOffset);
        Assert.Equal(BoundsSource.None, item.BoundsSource);
        Assert.Equal(SwapStatus.NoGeometry, item.Status);
        Assert.Null(PlacementPlanner.Plan(item, TransformMode.SwapCentersRotateShape));
    }

    /// <summary>Каждый режим даёт свой центр — разница видна до сохранения.</summary>
    [Theory]
    [InlineData(TransformMode.SwapCentersRotateShape, RotationDirection.CounterClockwise, 20, 10)]
    [InlineData(TransformMode.MirrorDiagonal, RotationDirection.CounterClockwise, 20, 10)]
    [InlineData(TransformMode.RotateAboutOrigin, RotationDirection.CounterClockwise, -20, 10)]
    [InlineData(TransformMode.RotateAboutOrigin, RotationDirection.Clockwise, 20, -10)]
    public void Modes_ProduceExpectedCenters(
        TransformMode mode, RotationDirection direction, double expectedX, double expectedY)
    {
        var center = new GlobalCoordinates(10, 20, 5);

        var moved = CenterTransform.Apply(center, mode, direction);

        Assert.Equal(expectedX, moved.X, 6);
        Assert.Equal(expectedY, moved.Y, 6);
        Assert.Equal(5, moved.Z, 6);
    }

    /// <summary>
    /// Поворот применяется вокруг собственного центра объекта: сам центр от направления
    /// поворота не зависит, а вот форма — да. Это и есть несогласованность из раздела 4 задания.
    /// </summary>
    [Fact]
    public void SwapCentersRotateShape_CenterDoesNotDependOnRotationDirection()
    {
        var center = new GlobalCoordinates(10, 20, 0);

        var counterClockwise = CenterTransform.Apply(center, TransformMode.SwapCentersRotateShape, RotationDirection.CounterClockwise);
        var clockwise = CenterTransform.Apply(center, TransformMode.SwapCentersRotateShape, RotationDirection.Clockwise);

        Assert.Equal(counterClockwise, clockwise);

        // Но матрицы разные: форма развернётся в противоположные стороны.
        Assert.NotEqual(
            CenterTransform.BuildMatrix(center, TransformMode.SwapCentersRotateShape, RotationDirection.CounterClockwise),
            CenterTransform.BuildMatrix(center, TransformMode.SwapCentersRotateShape, RotationDirection.Clockwise));
    }

    /// <summary>Смена режима в окне пересобирает предпросмотр центров, не трогая модель.</summary>
    [Fact]
    public async Task ChangingMode_UpdatesPreviewColumnsOnly()
    {
        using var source = Build(model =>
            TestGeometry.NewBoxProxy(model, "Cube", TestGeometry.PlacementAt(model, 10, 20, 0),
                -0.5, -0.5, -0.5, 0.5, 0.5, 0.5));

        using var viewModel = new MainViewModel(new StubDialogService());
        await viewModel.LoadFileAsync(source.Path);

        var row = Assert.Single(viewModel.Rows);
        Assert.Equal("10", row.CenterX);
        Assert.Equal("20", row.NewCenterX);
        Assert.Equal("Body", row.BoundsSource);
        Assert.Equal("точно", row.BoundsAccuracy);
        Assert.True(viewModel.RotationDirectionEnabled);

        viewModel.TransformMode = TransformMode.RotateAboutOrigin;

        var rotated = Assert.Single(viewModel.Rows);
        Assert.Equal("-20", rotated.NewCenterX);
        Assert.Equal("10", rotated.NewCenterY);

        viewModel.RotationDirection = RotationDirection.Clockwise;
        Assert.Equal("20", Assert.Single(viewModel.Rows).NewCenterX);

        // Направление поворота ни на что не влияет в режиме отражения — список выключается.
        viewModel.TransformMode = TransformMode.MirrorDiagonal;
        Assert.False(viewModel.RotationDirectionEnabled);

        // Исходные координаты точки вставки не изменились: правки не было.
        Assert.Equal("10", Assert.Single(viewModel.Rows).X);
    }

    /// <summary>
    /// Режим отражения не даёт нажать «Применить»: результат в размещение не записывается,
    /// и пользователь узнаёт об этом до сохранения, а не из отчёта об ошибках.
    /// </summary>
    [Fact]
    public async Task MirrorDiagonalMode_BlocksApplyWithExplanation()
    {
        using var source = Build(model =>
            TestGeometry.NewBoxProxy(model, "Cube", TestGeometry.PlacementAt(model, 10, 20, 0),
                -0.5, -0.5, -0.5, 0.5, 0.5, 0.5));

        using var viewModel = new MainViewModel(new StubDialogService());
        await viewModel.LoadFileAsync(source.Path);
        viewModel.OutputPath = source.Sibling("out.ifc");

        Assert.Null(viewModel.ModeProblem);
        Assert.True(viewModel.ApplyCommand.CanExecute(null));

        viewModel.TransformMode = TransformMode.MirrorDiagonal;

        Assert.NotNull(viewModel.ModeProblem);
        Assert.Contains("тройка осей всегда правая", viewModel.ModeProblem);
        Assert.False(viewModel.ApplyCommand.CanExecute(null));

        // Центры при этом продолжают показываться — сравнить режимы можно.
        Assert.Equal("20", Assert.Single(viewModel.Rows).NewCenterX);
    }

    /// <summary>Колонки центров уходят в CSV в том же режиме, что показан в таблице.</summary>
    [Fact]
    public void Csv_ContainsCenterColumnsForSelectedMode()
    {
        using var source = Build(model =>
            TestGeometry.NewBoxProxy(model, "Cube", TestGeometry.PlacementAt(model, 10, 20, 0),
                -0.5, -0.5, -0.5, 0.5, 0.5, 0.5));

        using var session = IfcSwapSession.Open(source.Path);

        var csv = new ReportWriter().Build(session.Report, TransformMode.RotateAboutOrigin);
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("Центр X", lines[0]);
        Assert.Contains("Источник габарита", lines[0]);
        Assert.Contains("точно", lines[1]);
        Assert.Contains("Body", lines[1]);
        Assert.Contains("-20", lines[1]);
    }

    private static GlobalCoordinates? Round(GlobalCoordinates? value) => value is { } point
        ? new GlobalCoordinates(Math.Round(point.X, 6), Math.Round(point.Y, 6), Math.Round(point.Z, 6))
        : null;

    private static TempFile Build(Action<IfcStore> build)
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            build(model);
            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }

    /// <summary>Диалоги в этих тестах не участвуют.</summary>
    private sealed class StubDialogService : IfcXySwap.App.Services.IDialogService
    {
        public string? PickIfcFile() => null;

        public string? PickOutputFile(string suggestedPath) => null;

        public string? PickCsvFile(string suggestedPath) => null;

        public bool Confirm(string title, string message) => true;

        public void ShowInfo(string title, string message)
        {
        }

        public void ShowText(string title, string content, string suggestedFileName)
        {
        }
    }
}
