using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IfcXySwap.App.Services;
using IfcXySwap.Core.Models;
using IfcXySwap.Core.Services;

namespace IfcXySwap.App.ViewModels;

/// <summary>
/// Состояние главного окна: выбор файла, анализ, применение правки, экспорт отчёта.
/// Вся работа с IFC делегируется <see cref="IfcSwapSession"/> из Core.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Предупреждение обязательно к показу по ТЗ: diff с исходником будет большим
    /// независимо от объёма правки.
    /// </summary>
    public const string RewriteWarning =
        "xBIM сохраняет файл целиком: изменятся заголовок (FILE_NAME, FILE_DESCRIPTION), " +
        "порядок и нумерация сущностей, форматирование чисел.\n\n" +
        "Поэтому текстовый diff с исходным файлом будет большим, даже если изменены всего две координаты. " +
        "Это ожидаемое поведение библиотеки, а не ошибка утилиты.\n\n" +
        "Исходный файл не перезаписывается.";

    private readonly IDialogService _dialogs;

    private IfcSwapSession? _session;
    private CancellationTokenSource? _cancellation;
    private bool _rewriteWarningShown;
    private bool _disposed;

    public MainViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    /// <summary>Строки таблицы.</summary>
    public ObservableCollection<ProxyRowViewModel> Rows { get; } = [];

    /// <summary>Путь к исходному файлу.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFile))]
    [NotifyPropertyChangedFor(nameof(SourceFileName))]
    [NotifyPropertyChangedFor(nameof(OutputPathProblem))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private string? _sourcePath;

    /// <summary>Путь сохранения результата.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputPathProblem))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private string? _outputPath;

    /// <summary>Идёт длительная операция.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(OpenFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeOutputPathCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowDiagnosticsCommand))]
    private bool _isBusy;

    /// <summary>Процент выполнения текущей стадии; <c>null</c> — объём работы неизвестен.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    private int? _progressPercent;

    /// <summary>Текущая стадия и пояснение.</summary>
    [ObservableProperty]
    private string _statusMessage = "Откройте IFC-файл или перетащите его в окно.";

    /// <summary>Текст последней ошибки; <c>null</c> — ошибок нет.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>Подробности ошибки (стек вызовов) — раскрываются по требованию.</summary>
    [ObservableProperty]
    private string? _errorDetails;

    /// <summary>Сводка по файлу.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(SummaryLines))]
    [NotifyPropertyChangedFor(nameof(BlockingReason))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportReportCommand))]
    private SwapReport? _report;

    /// <summary>Правка применена и файл сохранён.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _isApplied;

    /// <summary>
    /// Режим преобразования. Пока влияет только на предпросмотр центров в таблице:
    /// правка по второму заданию ещё не реализована.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotationDirectionEnabled))]
    [NotifyPropertyChangedFor(nameof(ModeProblem))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private TransformMode _transformMode = TransformMode.SwapCentersRotateShape;

    /// <summary>Направление поворота на 90°.</summary>
    [ObservableProperty]
    private RotationDirection _rotationDirection = RotationDirection.CounterClockwise;

    /// <summary>
    /// Что считается преобразуемым телом: отдельный объект или группа соприкасающихся.
    /// </summary>
    /// <remarks>
    /// По умолчанию — группами: объекты, собранные встык (отрезки трубы, секции лотка),
    /// поодиночке разворачиваются каждый вокруг своего центра, и линия рассыпается.
    /// Для файлов, где каждый объект самостоятелен, режимы дают одинаковый результат —
    /// группа из одного объекта преобразуется вокруг собственного центра.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryLines))]
    private TransformScope _transformScope = TransformScope.Group;

    /// <summary>Диагностика структуры файла, собранная при открытии.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryLines))]
    [NotifyPropertyChangedFor(nameof(StructureVerdict))]
    [NotifyCanExecuteChangedFor(nameof(ShowDiagnosticsCommand))]
    private StructureProbeReport? _structure;

    /// <summary>Доступные режимы преобразования — источник для выпадающего списка.</summary>
    public IReadOnlyList<TransformMode> TransformModes { get; } = Enum.GetValues<TransformMode>();

    /// <summary>Доступные направления поворота.</summary>
    public IReadOnlyList<RotationDirection> RotationDirections { get; } = Enum.GetValues<RotationDirection>();

    /// <summary>Доступные области преобразования.</summary>
    public IReadOnlyList<TransformScope> TransformScopes { get; } = Enum.GetValues<TransformScope>();

    /// <summary>Направление поворота имеет смысл не во всех режимах.</summary>
    public bool RotationDirectionEnabled => TransformMode.UsesRotationDirection();

    /// <summary>
    /// Почему выбранный режим нельзя применить, либо <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Отражение (определитель −1) не выражается через <c>IfcAxis2Placement</c>: там ось Y
    /// выводится как Z × X, то есть тройка осей всегда правая. Записать «ближайший» поворот
    /// значило бы отдать пользователю правдоподобный, но неверный файл, поэтому режим
    /// доступен только для сравнения центров в таблице.
    /// </remarks>
    public string? ModeProblem => TransformMode == TransformMode.MirrorDiagonal
        ? "Отражение относительно диагонали нельзя записать в размещение: в IfcAxis2Placement " +
          "тройка осей всегда правая. Режим доступен только для сравнения центров; " +
          "для зеркального результата нужна правка геометрии."
        : null;

    /// <summary>Файл выбран.</summary>
    public bool HasFile => !string.IsNullOrWhiteSpace(SourcePath);

    /// <summary>Имя исходного файла для заголовка.</summary>
    public string SourceFileName => string.IsNullOrWhiteSpace(SourcePath) ? "файл не выбран" : Path.GetFileName(SourcePath);

    /// <summary>Анализ выполнен.</summary>
    public bool HasReport => Report is not null;

    /// <summary>Есть текст ошибки для панели ошибок.</summary>
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    /// <summary>Длительная операция не выполняется.</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>Прогресс-бар в режиме «бегущей строки».</summary>
    public bool IsProgressIndeterminate => IsBusy && ProgressPercent is null;

    /// <summary>Причина, по которой сохранение невозможно.</summary>
    public string? BlockingReason => Report?.BlockingReason;

    /// <summary>Текст предупреждения о перезаписи файла — выводится в окне постоянно.</summary>
    public static string RewriteWarningText => RewriteWarning;

    /// <summary>Проблема с выбранным путём сохранения либо <c>null</c>.</summary>
    public string? OutputPathProblem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(OutputPath))
                return string.IsNullOrWhiteSpace(SourcePath) ? null : "Укажите путь сохранения.";

            if (IfcXySwapper.IsSamePath(SourcePath, OutputPath))
                return "Путь сохранения совпадает с исходным файлом. Исходный файл не перезаписывается.";

            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(OutputPath));
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    return $"Каталог не существует: {directory}";
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return "Некорректный путь сохранения.";
            }

            return null;
        }
    }

    /// <summary>
    /// Вывод диагностики одной строкой. Показывается в сводке до того, как пользователь
    /// нажмёт «Применить»: если геометрия задана в мировых координатах, правка размещения
    /// ничего не изменит, и знать об этом нужно заранее.
    /// </summary>
    public string? StructureVerdict => Structure is { ProxiesFound: > 0 } structure ? structure.VerdictLine : null;

    /// <summary>Строки панели сводки.</summary>
    public IReadOnlyList<string> SummaryLines
    {
        get
        {
            if (Report is not { } report)
                return [];

            var lines = new List<string>
            {
                $"Схема: {report.Schema}",
                $"Всего сущностей: {report.TotalEntities:N0}",
                $"Найдено IfcBuildingElementProxy: {report.ProxiesFound:N0}",
                $"Будет изменено: {report.WillChange:N0}",
                $"Пропущено: {report.Skipped:N0}",
            };

            lines.AddRange(report.SkipReasons
                .OrderByDescending(reason => reason.Value)
                .Select(reason => $"    · {reason.Key.ToDisplayString()}: {reason.Value:N0}"));

            if (report.PointsCloned > 0)
                lines.Add($"Создано новых точек вставки: {report.PointsCloned:N0}");
            if (report.PlacementsCloned > 0)
                lines.Add($"Клонировано размещений: {report.PlacementsCloned:N0}");
            if (report.Swapped > 0)
                lines.Add($"Изменено объектов: {report.Swapped:N0}");
            if (report.DerivedTypesFound.Count > 0)
                lines.Add($"Наследники прокси в выборке: {string.Join(", ", report.DerivedTypesFound)}");

            // Группировку пользователь должен видеть до правки: от неё зависит, вокруг чего
            // повернутся объекты, а неверно собранная группа развернёт их вокруг чужого центра.
            if (report.MultiMemberGroups > 0)
            {
                lines.Add($"Групп соприкасающихся: {report.MultiMemberGroups:N0} " +
                          $"(объектов в них: {report.GroupedProxies:N0} из {report.ProxiesFound:N0})");
                lines.Add($"    · размеры групп: {DescribeGroupSizes(report)}");
            }
            else if (report.ProxiesFound > 0)
            {
                lines.Add("Соприкасающихся объектов не найдено — режимы преобразования равнозначны");
            }

            if (StructureVerdict is { } verdict)
                lines.Add($"Диагностика: {verdict}");

            return lines;
        }
    }

    /// <summary>Сколько групп какого размера нашлось — «3 × 3 объекта, 1 × 5 объектов».</summary>
    private static string DescribeGroupSizes(SwapReport report) => string.Join(", ", report.Groups
        .Where(group => !group.IsSingle)
        .GroupBy(group => group.Size)
        .OrderByDescending(sizes => sizes.Key)
        .Select(sizes => $"{sizes.Count()} × по {sizes.Key} объекта"));

    /// <summary>Открыть файл через диалог.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task OpenFileAsync()
    {
        var path = _dialogs.PickIfcFile();
        if (path is not null)
            await LoadFileAsync(path);
    }

    /// <summary>
    /// Загрузить и проанализировать файл. Вызывается из диалога и из drag &amp; drop.
    /// </summary>
    public async Task LoadFileAsync(string path)
    {
        if (IsBusy)
            return;

        ClearError();
        ResetSession();

        SourcePath = path;
        OutputPath = IfcSwapSession.SuggestOutputPath(path);
        IsApplied = false;

        await RunAsync(async token =>
        {
            var progress = CreateProgress();
            _session = await IfcSwapSession.OpenAsync(path, progress, token);
            Report = _session.Report;
            Structure = _session.Structure;
            RebuildRows();

            StatusMessage = Report.ProxiesFound == 0
                ? "IfcBuildingElementProxy в файле не найдены — сохранять нечего."
                : $"Готово: найдено {Report.ProxiesFound:N0}, к обработке {Report.Processable:N0}, к изменению {Report.WillChange:N0}.";
        }, "Не удалось открыть файл");
    }

    /// <summary>Применить обмен и сохранить результат.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_session is null || string.IsNullOrWhiteSpace(OutputPath))
            return;

        // Предупреждение о полной перезаписи файла показывается один раз — перед первым сохранением.
        if (!_rewriteWarningShown)
        {
            _rewriteWarningShown = true;
            if (!_dialogs.Confirm("Как xBIM сохраняет файл", RewriteWarning))
            {
                StatusMessage = "Сохранение отменено.";
                return;
            }
        }

        ClearError();
        var outputPath = OutputPath;

        await RunAsync(async token =>
        {
            var report = await _session.ApplyAndSaveAsync(
                outputPath, TransformMode, RotationDirection, CreateProgress(), token, TransformScope);

            Report = report;
            RebuildRows();
            IsApplied = true;

            var failed = report.Items.Count(i => i.Status == SwapStatus.Failed);
            StatusMessage = failed == 0
                ? $"Сохранено: {outputPath}. Изменено объектов: {report.Swapped:N0}."
                : $"Сохранено: {outputPath}. Изменено объектов: {report.Swapped:N0}, с ошибкой: {failed:N0}.";
        }, "Не удалось применить правку");
    }

    private bool CanApply() =>
        IsIdle && _session is not null && !IsApplied &&
        Report is { CanSave: true } && OutputPathProblem is null && ModeProblem is null;

    /// <summary>Выбрать другой путь сохранения.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void ChangeOutputPath()
    {
        var suggested = OutputPath ?? (SourcePath is null ? string.Empty : IfcSwapSession.SuggestOutputPath(SourcePath));
        var picked = _dialogs.PickOutputFile(suggested);
        if (picked is not null)
            OutputPath = picked;
    }

    /// <summary>Выгрузить отчёт в CSV.</summary>
    [RelayCommand(CanExecute = nameof(CanExportReport))]
    private void ExportReport()
    {
        if (Report is not { } report)
            return;

        var suggested = SourcePath is null
            ? "report.csv"
            : Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(SourcePath)) ?? string.Empty,
                Path.GetFileNameWithoutExtension(SourcePath) + "_xy_report.csv");

        var path = _dialogs.PickCsvFile(suggested);
        if (path is null)
            return;

        try
        {
            new ReportWriter().Write(report, path, TransformMode, RotationDirection, TransformScope);
            StatusMessage = $"Отчёт сохранён: {path}";
        }
        catch (Exception ex)
        {
            ShowError("Не удалось сохранить отчёт", ex);
        }
    }

    private bool CanExportReport() => IsIdle && Report is not null;

    /// <summary>Показать диагностику структуры файла в отдельном окне.</summary>
    [RelayCommand(CanExecute = nameof(CanShowDiagnostics))]
    private void ShowDiagnostics()
    {
        if (Structure is not { } structure)
            return;

        var suggested = SourcePath is null
            ? "diagnostics.txt"
            : Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(SourcePath)) ?? string.Empty,
                Path.GetFileNameWithoutExtension(SourcePath) + "_diagnostics.txt");

        _dialogs.ShowText($"Диагностика файла — {SourceFileName}", BuildDiagnosticsText(structure), suggested);
    }

    private bool CanShowDiagnostics() => IsIdle && Structure is not null;

    /// <summary>Текст диагностики — вынесен отдельно, чтобы его можно было проверить тестом.</summary>
    public string BuildDiagnosticsText(StructureProbeReport structure) =>
        new StructureProbeWriter().Build(structure, Report?.Groups);

    /// <summary>Отменить текущую операцию.</summary>
    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _cancellation?.Cancel();
        StatusMessage = "Отмена…";
    }

    /// <summary>Скрыть панель ошибок.</summary>
    [RelayCommand]
    private void ClearError()
    {
        ErrorMessage = null;
        ErrorDetails = null;
    }

    /// <summary>
    /// Обёртка длительной операции: прогресс, отмена и разбор исключений в одном месте,
    /// чтобы приложение не падало ни при каком исходе.
    /// </summary>
    private async Task RunAsync(Func<CancellationToken, Task> operation, string errorTitle)
    {
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();

        IsBusy = true;
        ProgressPercent = null;

        try
        {
            await operation(_cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Операция отменена.";
        }
        catch (Exception ex)
        {
            ShowError(errorTitle, ex);
        }
        finally
        {
            IsBusy = false;
            ProgressPercent = null;
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    /// <summary>Прогресс приходит из фонового потока — маршалинг делает <see cref="Progress{T}"/>.</summary>
    private IProgress<SwapProgress> CreateProgress() => new Progress<SwapProgress>(update =>
    {
        ProgressPercent = update.Percent;
        StatusMessage = $"{update.StageTitle}: {update.Message}";
    });

    private void RebuildRows()
    {
        Rows.Clear();
        if (Report is not { } report)
            return;

        foreach (var item in report.Items)
            Rows.Add(new ProxyRowViewModel(item, TransformMode, RotationDirection, TransformScope));
    }

    /// <summary>Смена режима меняет только предпросмотр центров — модель не трогается.</summary>
    partial void OnTransformModeChanged(TransformMode value) => RebuildRows();

    partial void OnRotationDirectionChanged(RotationDirection value) => RebuildRows();

    /// <summary>
    /// Группы посчитаны при открытии файла, поэтому переключение области преобразования
    /// пересобирает только строки — файл заново не разбирается.
    /// </summary>
    partial void OnTransformScopeChanged(TransformScope value) => RebuildRows();

    private void ShowError(string title, Exception exception)
    {
        ErrorMessage = $"{title}: {exception.Message}";
        ErrorDetails = exception.ToString();
        StatusMessage = title;
    }

    private void ResetSession()
    {
        _session?.Dispose();
        _session = null;
        Report = null;
        Structure = null;
        Rows.Clear();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
        _session?.Dispose();
        _session = null;
    }
}
