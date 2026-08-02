using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;
using Xbim.Common.Step21;
using Xbim.Ifc;

namespace IfcXySwap.Tests;

/// <summary>
/// Отчёт о прогрессе и отмена — то, на чём держится отзывчивость интерфейса.
/// </summary>
public sealed class ProgressAndCancellationTests
{
    /// <summary>Все стадии длительной операции доходят до подписчика.</summary>
    [Fact]
    public void Open_ReportsIndexingAndAnalyzingStages()
    {
        using var source = BuildFile(proxyCount: 40);
        var stages = new List<SwapStage>();
        var progress = new SynchronousProgress<SwapProgress>(update => stages.Add(update.Stage));

        using var session = IfcSwapSession.Open(source.Path, progress);

        Assert.Contains(SwapStage.Opening, stages);
        Assert.Contains(SwapStage.Indexing, stages);
        Assert.Contains(SwapStage.Measuring, stages);
        Assert.Contains(SwapStage.Analyzing, stages);
        Assert.Contains(SwapStage.Done, stages);
    }

    /// <summary>Прогресс применения и сохранения тоже отдаётся наружу.</summary>
    [Fact]
    public void ApplyAndSave_ReportsApplyingAndSavingStages()
    {
        using var source = BuildFile(proxyCount: 10);
        using var session = IfcSwapSession.Open(source.Path);

        var stages = new List<SwapStage>();
        var progress = new SynchronousProgress<SwapProgress>(update => stages.Add(update.Stage));

        session.ApplyAndSave(source.Sibling("out.ifc"), progress: progress);

        Assert.Contains(SwapStage.Applying, stages);
        Assert.Contains(SwapStage.Saving, stages);
        Assert.Contains(SwapStage.Done, stages);
    }

    /// <summary>Проценты стадии не выходят за 0..100.</summary>
    [Fact]
    public void ReportedPercentages_StayWithinRange()
    {
        using var source = BuildFile(proxyCount: 30);
        var percentages = new List<int>();
        var progress = new SynchronousProgress<SwapProgress>(update =>
        {
            if (update.Percent is { } percent)
                percentages.Add(percent);
        });

        using var session = IfcSwapSession.Open(source.Path, progress);

        Assert.NotEmpty(percentages);
        Assert.All(percentages, percent => Assert.InRange(percent, 0, 100));
    }

    /// <summary>Отмена во время открытия прерывает работу исключением отмены.</summary>
    [Fact]
    public void Cancellation_DuringOpen_ThrowsOperationCanceled()
    {
        using var source = BuildFile(proxyCount: 50);
        using var cancellation = new CancellationTokenSource();

        // Отменяем, как только дошли до индексации.
        var progress = new SynchronousProgress<SwapProgress>(update =>
        {
            if (update.Stage == SwapStage.Indexing)
                cancellation.Cancel();
        });

        Assert.Throws<OperationCanceledException>(() =>
            IfcSwapSession.Open(source.Path, progress, cancellation.Token));
    }

    /// <summary>Отмена до начала применения не оставляет выходной файл.</summary>
    [Fact]
    public void Cancellation_BeforeApply_LeavesNoOutputFile()
    {
        using var source = BuildFile(proxyCount: 5);
        using var session = IfcSwapSession.Open(source.Path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var output = source.Sibling("out.ifc");

        Assert.Throws<OperationCanceledException>(() => session.ApplyAndSave(output, cancellationToken: cancellation.Token));
        Assert.False(File.Exists(output));
    }

    /// <summary>Асинхронная обёртка возвращает тот же результат, что и синхронная.</summary>
    [Fact]
    public async Task OpenAsync_ProducesSameReportAsSynchronousOpen()
    {
        using var source = BuildFile(proxyCount: 3);

        using var session = await IfcSwapSession.OpenAsync(source.Path);

        Assert.Equal(3, session.Report.ProxiesFound);
        Assert.Equal(3, session.Report.WillChange);

        var report = await session.ApplyAndSaveAsync(source.Sibling("out.ifc"));
        Assert.Equal(3, report.Swapped);
    }

    private static TempFile BuildFile(int proxyCount)
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            for (var i = 1; i <= proxyCount; i++)
                TestModels.NewBoxProxy(model, $"Proxy{i}", TestModels.NewLocalPlacementAt(model, i, i * 10, i * 100));

            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }

    /// <summary>
    /// <see cref="Progress{T}"/> доставляет уведомления через пул потоков, что делает тест
    /// недетерминированным. Здесь обработчик вызывается синхронно, прямо в рабочем потоке.
    /// </summary>
    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
