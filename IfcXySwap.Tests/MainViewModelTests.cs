using IfcXySwap.App.Services;
using IfcXySwap.App.ViewModels;
using Xbim.Common.Step21;
using Xbim.Ifc;

namespace IfcXySwap.Tests;

/// <summary>
/// Логика главного окна: состояния команд, валидация пути сохранения,
/// разовое предупреждение о перезаписи и обработка ошибок без падения.
/// </summary>
public sealed class MainViewModelTests
{
    /// <summary>После загрузки файла заполняются таблица, сводка и путь сохранения по умолчанию.</summary>
    [Fact]
    public async Task LoadFile_FillsRowsSummaryAndDefaultOutputPath()
    {
        using var source = BuildFile();
        var dialogs = new FakeDialogService();
        using var viewModel = new MainViewModel(dialogs);

        await viewModel.LoadFileAsync(source.Path);

        Assert.True(viewModel.HasFile);
        Assert.True(viewModel.HasReport);
        Assert.False(viewModel.HasError);
        Assert.Equal(4, viewModel.Rows.Count);
        Assert.Equal(Path.GetFileNameWithoutExtension(source.Path) + "_xy.ifc", Path.GetFileName(viewModel.OutputPath));
        Assert.Contains(viewModel.SummaryLines, line => line.Contains("Найдено IfcBuildingElementProxy: 4"));
        Assert.Contains(viewModel.SummaryLines, line => line.Contains("Будет изменено: 3"));
        Assert.Null(viewModel.OutputPathProblem);
        Assert.True(viewModel.ApplyCommand.CanExecute(null));
    }

    /// <summary>Кнопка «Применить и сохранить» недоступна, пока файл не открыт.</summary>
    [Fact]
    public void ApplyCommand_IsDisabledWithoutFile()
    {
        using var viewModel = new MainViewModel(new FakeDialogService());

        Assert.False(viewModel.ApplyCommand.CanExecute(null));
        Assert.False(viewModel.ExportReportCommand.CanExecute(null));
        Assert.True(viewModel.OpenFileCommand.CanExecute(null));
    }

    /// <summary>Файл без прокси: сохранять нечего, причина показана.</summary>
    [Fact]
    public async Task FileWithoutProxies_BlocksApplyAndExplainsWhy()
    {
        using var source = BuildFile(withProxies: false);
        using var viewModel = new MainViewModel(new FakeDialogService());

        await viewModel.LoadFileAsync(source.Path);

        Assert.Empty(viewModel.Rows);
        Assert.False(viewModel.ApplyCommand.CanExecute(null));
        Assert.NotNull(viewModel.BlockingReason);
        Assert.Contains("не найдено", viewModel.BlockingReason);
    }

    /// <summary>Путь сохранения, совпадающий с исходным, блокирует применение.</summary>
    [Fact]
    public async Task OutputPathEqualToSource_IsRejected()
    {
        using var source = BuildFile();
        using var viewModel = new MainViewModel(new FakeDialogService());
        await viewModel.LoadFileAsync(source.Path);

        viewModel.OutputPath = source.Path;

        Assert.NotNull(viewModel.OutputPathProblem);
        Assert.Contains("совпадает с исходным", viewModel.OutputPathProblem);
        Assert.False(viewModel.ApplyCommand.CanExecute(null));
    }

    /// <summary>Несуществующий каталог сохранения распознаётся до запуска операции.</summary>
    [Fact]
    public async Task OutputPathInMissingDirectory_IsRejected()
    {
        using var source = BuildFile();
        using var viewModel = new MainViewModel(new FakeDialogService());
        await viewModel.LoadFileAsync(source.Path);

        viewModel.OutputPath = Path.Combine(source.Sibling("нет-такого-каталога"), "out.ifc");

        Assert.NotNull(viewModel.OutputPathProblem);
        Assert.False(viewModel.ApplyCommand.CanExecute(null));
    }

    /// <summary>Предупреждение о полной перезаписи файла показывается ровно один раз.</summary>
    [Fact]
    public async Task RewriteWarning_IsShownOnceBeforeFirstSave()
    {
        using var source = BuildFile();
        var dialogs = new FakeDialogService();
        using var viewModel = new MainViewModel(dialogs);
        await viewModel.LoadFileAsync(source.Path);

        viewModel.OutputPath = source.Sibling("first.ifc");
        await viewModel.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(1, dialogs.ConfirmCalls);
        Assert.Contains("сохраняет файл целиком", dialogs.LastConfirmMessage);
        Assert.True(viewModel.IsApplied);
        Assert.True(File.Exists(source.Sibling("first.ifc")));

        // Повторное применение к той же сессии запрещено — команда становится недоступной.
        Assert.False(viewModel.ApplyCommand.CanExecute(null));
    }

    /// <summary>Отказ в диалоге предупреждения отменяет сохранение.</summary>
    [Fact]
    public async Task DecliningRewriteWarning_CancelsSaving()
    {
        using var source = BuildFile();
        var dialogs = new FakeDialogService { ConfirmResult = false };
        using var viewModel = new MainViewModel(dialogs);
        await viewModel.LoadFileAsync(source.Path);

        var output = source.Sibling("out.ifc");
        viewModel.OutputPath = output;
        await viewModel.ApplyCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsApplied);
        Assert.False(File.Exists(output));
        Assert.Contains("отменено", viewModel.StatusMessage);
    }

    /// <summary>После применения таблица показывает итоговые статусы.</summary>
    [Fact]
    public async Task AfterApply_RowsShowFinalStatuses()
    {
        using var source = BuildFile();
        using var viewModel = new MainViewModel(new FakeDialogService());
        await viewModel.LoadFileAsync(source.Path);

        viewModel.OutputPath = source.Sibling("out.ifc");
        await viewModel.ApplyCommand.ExecuteAsync(null);

        Assert.Contains(viewModel.Rows, row => row.Status == "Изменено");
        Assert.Contains(viewModel.Rows, row => row.Status == "Нет ObjectPlacement");
        Assert.Contains(viewModel.SummaryLines, line => line.Contains("Изменено объектов: 3"));
    }

    /// <summary>Битый файл не роняет приложение — текст ошибки уходит в панель ошибок.</summary>
    [Fact]
    public async Task BrokenFile_ShowsErrorInsteadOfCrashing()
    {
        using var temp = new TempFile();
        await File.WriteAllTextAsync(temp.Path, "это не IFC-файл");

        using var viewModel = new MainViewModel(new FakeDialogService());
        await viewModel.LoadFileAsync(temp.Path);

        Assert.True(viewModel.HasError);
        Assert.NotNull(viewModel.ErrorDetails);
        Assert.False(viewModel.HasReport);
        Assert.False(viewModel.IsBusy);
    }

    /// <summary>Отсутствующий файл тоже обрабатывается как ошибка, а не как исключение наружу.</summary>
    [Fact]
    public async Task MissingFile_ShowsError()
    {
        using var viewModel = new MainViewModel(new FakeDialogService());

        await viewModel.LoadFileAsync(Path.Combine(Path.GetTempPath(), "нет-такого-файла.ifc"));

        Assert.True(viewModel.HasError);
        Assert.False(viewModel.IsBusy);
    }

    /// <summary>Панель ошибок закрывается по команде.</summary>
    [Fact]
    public async Task ClearError_HidesErrorPanel()
    {
        using var viewModel = new MainViewModel(new FakeDialogService());
        await viewModel.LoadFileAsync(Path.Combine(Path.GetTempPath(), "нет-такого-файла.ifc"));
        Assert.True(viewModel.HasError);

        viewModel.ClearErrorCommand.Execute(null);

        Assert.False(viewModel.HasError);
        Assert.Null(viewModel.ErrorDetails);
    }

    /// <summary>Экспорт отчёта пишет CSV по выбранному пути.</summary>
    [Fact]
    public async Task ExportReport_WritesCsv()
    {
        using var source = BuildFile();
        var csvPath = source.Sibling("report.csv");
        var dialogs = new FakeDialogService { CsvPath = csvPath };
        using var viewModel = new MainViewModel(dialogs);
        await viewModel.LoadFileAsync(source.Path);

        viewModel.ExportReportCommand.Execute(null);

        Assert.True(File.Exists(csvPath));
        var content = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("EntityLabel", content);
        Assert.Contains(csvPath, viewModel.StatusMessage);
    }

    /// <summary>
    /// Диагностика доступна сразу после загрузки — до нажатия «Применить» — и открывается
    /// отдельным окном с полным текстом отчёта.
    /// </summary>
    [Fact]
    public async Task Diagnostics_IsAvailableAfterLoadAndShowsReport()
    {
        using var source = BuildFile();
        var dialogs = new FakeDialogService();
        using var viewModel = new MainViewModel(dialogs);

        Assert.False(viewModel.ShowDiagnosticsCommand.CanExecute(null));

        await viewModel.LoadFileAsync(source.Path);

        Assert.True(viewModel.ShowDiagnosticsCommand.CanExecute(null));
        Assert.NotNull(viewModel.StructureVerdict);
        Assert.Contains(viewModel.SummaryLines, line => line.StartsWith("Диагностика:", StringComparison.Ordinal));

        viewModel.ShowDiagnosticsCommand.Execute(null);

        Assert.NotNull(dialogs.LastText);
        Assert.Contains("ДИАГНОСТИКА СТРУКТУРЫ ФАЙЛА", dialogs.LastText);
        Assert.Contains("ВЫВОД", dialogs.LastText);
    }

    /// <summary>Открытие второго файла сбрасывает состояние от первого.</summary>
    [Fact]
    public async Task LoadingSecondFile_ResetsPreviousState()
    {
        using var first = BuildFile();
        using var second = BuildFile(withProxies: false);
        using var viewModel = new MainViewModel(new FakeDialogService());

        await viewModel.LoadFileAsync(first.Path);
        Assert.NotEmpty(viewModel.Rows);

        await viewModel.LoadFileAsync(second.Path);

        Assert.Empty(viewModel.Rows);
        Assert.False(viewModel.IsApplied);
        Assert.Equal(second.Path, viewModel.SourcePath);
    }

    /// <summary>Модель, где всё содержимое разобрано: 2 к обмену, 1 без изменений, 1 пропущен.</summary>
    private static TempFile BuildFile(bool withProxies = true)
    {
        using var model = TestModels.CreateModel(XbimSchemaVersion.Ifc4);
        using (var transaction = model.BeginTransaction("build"))
        {
            TestModels.NewProduct(model, "IfcWall", "Wall", TestModels.NewLocalPlacementAt(model, 1, 1, 1));

            if (withProxies)
            {
                TestModels.NewBoxProxy(model, "A", TestModels.NewLocalPlacementAt(model, 10, 20, 30));
                TestModels.NewBoxProxy(model, "B", TestModels.NewLocalPlacementAt(model, -1, 2, 0));
                TestModels.NewBoxProxy(model, "Equal", TestModels.NewLocalPlacementAt(model, 5, 5, 5));
                TestModels.NewBoxProxy(model, "NoPlacement");
            }

            transaction.Commit();
        }

        return TestModels.SaveToTempFile(model);
    }

    /// <summary>Диалоги-заглушки: фиксируют вызовы и возвращают заранее заданные значения.</summary>
    private sealed class FakeDialogService : IDialogService
    {
        public string? IfcPath { get; init; }

        public string? OutputPath { get; init; }

        public string? CsvPath { get; init; }

        public bool ConfirmResult { get; init; } = true;

        public int ConfirmCalls { get; private set; }

        public string? LastConfirmMessage { get; private set; }

        /// <summary>Текст, переданный в окно диагностики.</summary>
        public string? LastText { get; private set; }

        public string? PickIfcFile() => IfcPath;

        public string? PickOutputFile(string suggestedPath) => OutputPath;

        public string? PickCsvFile(string suggestedPath) => CsvPath;

        public bool Confirm(string title, string message)
        {
            ConfirmCalls++;
            LastConfirmMessage = message;
            return ConfirmResult;
        }

        public void ShowInfo(string title, string message)
        {
        }

        public void ShowText(string title, string content, string suggestedFileName) => LastText = content;
    }
}
