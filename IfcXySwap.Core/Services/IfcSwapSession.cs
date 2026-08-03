using IfcXySwap.Core.Models;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.IO;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Работа с одним файлом от открытия до сохранения. Модель остаётся открытой между
/// анализом и применением правки — большой файл не разбирается повторно.
/// </summary>
/// <remarks>
/// Класс не потокобезопасен: рассчитан на последовательный сценарий «открыть → проанализировать →
/// применить». Все длительные методы принимают <see cref="CancellationToken"/>.
/// </remarks>
public sealed class IfcSwapSession : IDisposable
{
    private readonly IfcStore _model;
    private readonly CartesianPointUsageIndex _usageIndex;
    private bool _disposed;

    private IfcSwapSession(
        IfcStore model,
        CartesianPointUsageIndex usageIndex,
        SwapReport report,
        StructureProbeReport structure,
        string sourcePath)
    {
        _model = model;
        _usageIndex = usageIndex;
        Report = report;
        Structure = structure;
        SourcePath = sourcePath;
    }

    /// <summary>Путь к исходному файлу.</summary>
    public string SourcePath { get; }

    /// <summary>Результат анализа; строки отчёта дополняются после применения правки.</summary>
    public SwapReport Report { get; private set; }

    /// <summary>
    /// Диагностика структуры файла, собранная при открытии: где фактически заданы координаты
    /// объектов. Пользователь видит её до того, как нажмёт «Применить».
    /// </summary>
    public StructureProbeReport Structure { get; }

    /// <summary>Схема открытой модели.</summary>
    public XbimSchemaVersion Schema => _model.SchemaVersion;

    /// <summary>Правка уже применена — повторное применение запрещено.</summary>
    public bool IsApplied { get; private set; }

    /// <summary>
    /// Открыть файл и сразу проанализировать его, ничего не изменяя.
    /// </summary>
    /// <exception cref="FileNotFoundException">Файл не найден.</exception>
    /// <exception cref="NotSupportedException">Схема файла не поддерживается.</exception>
    public static Task<IfcSwapSession> OpenAsync(
        string path,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default,
        double groupTolerance = ProxyGroupIndex.DefaultTolerance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(() => Open(path, progress, cancellationToken, groupTolerance), cancellationToken);
    }

    /// <summary>Синхронный вариант <see cref="OpenAsync"/> — используется в тестах.</summary>
    /// <param name="groupTolerance">
    /// Наибольший зазор между габаритами, при котором объекты считаются одной группой.
    /// Разбиение строится всегда — переключение режима в окне не требует повторного разбора файла.
    /// </param>
    public static IfcSwapSession Open(
        string path,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default,
        double groupTolerance = ProxyGroupIndex.DefaultTolerance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
            throw new FileNotFoundException($"Файл не найден: {path}", path);

        progress?.Report(new SwapProgress(SwapStage.Opening, null, $"Открытие {Path.GetFileName(path)}"));
        IfcModelProviders.EnsureConfigured();

        IfcStore? model = null;
        try
        {
            // ReadWrite обязателен: с доступом Read правка не пройдёт.
            // Крупные файлы xBIM сам переведёт на Esent-хранилище (см. IfcModelProviders).
            model = IfcStore.Open(
                path,
                IfcEditorCredentials.Create(),
                ifcDatabaseSizeThreshHold: null,
                progDelegate: (percent, _) =>
                    progress?.Report(new SwapProgress(SwapStage.Opening, percent, "Разбор файла")),
                accessMode: XbimDBAccess.ReadWrite);

            cancellationToken.ThrowIfCancellationRequested();

            if (SchemaEntityFactoryResolver.Resolve(model.SchemaVersion) is null)
                throw new NotSupportedException(SchemaEntityFactoryResolver.DescribeUnsupported(model.SchemaVersion));

            var usageIndex = CartesianPointUsageIndex.Build(model, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Габариты считаются один раз: они нужны и таблице (центры), и диагностике.
            var geometryIndex = ProxyGeometryIndex.Build(model, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Группы строятся по тем же габаритам: объекты, собранные встык, должны
            // поворачиваться вокруг общего центра, а не каждый вокруг своего.
            var groupIndex = ProxyGroupIndex.Build(
                geometryIndex,
                model.Instances.OfType<IIfcBuildingElementProxy>().Select(p => p.EntityLabel),
                groupTolerance,
                progress,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var report = new IfcAnalyzer().Analyze(
                model, usageIndex, path, geometryIndex, progress, cancellationToken, groupIndex);
            cancellationToken.ThrowIfCancellationRequested();

            // Диагностика структуры идёт сразу за анализом: решение «правка размещения вообще
            // что-нибудь изменит?» должно быть у пользователя до нажатия «Применить».
            var structure = new IfcStructureProbe().Probe(
                model, path, IfcStructureProbe.DefaultDetailLimit, geometryIndex, progress, cancellationToken);

            progress?.Report(new SwapProgress(SwapStage.Done, 100,
                $"Анализ завершён: найдено прокси {report.ProxiesFound:N0}, к обработке {report.Processable:N0}"));

            return new IfcSwapSession(model, usageIndex, report, structure, path);
        }
        catch
        {
            model?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Применить обмен и сохранить результат в новый файл.
    /// </summary>
    /// <exception cref="InvalidOperationException">Нечего обрабатывать или правка уже применена.</exception>
    /// <exception cref="ArgumentException">Путь сохранения совпадает с исходным.</exception>
    public Task<SwapReport> ApplyAndSaveAsync(
        string outputPath,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default,
        TransformScope scope = TransformScope.Group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        return Task.Run(() => ApplyAndSave(outputPath, mode, direction, progress, cancellationToken, scope), cancellationToken);
    }

    /// <summary>Синхронный вариант <see cref="ApplyAndSaveAsync"/> — используется в тестах.</summary>
    public SwapReport ApplyAndSave(
        string outputPath,
        TransformMode mode = TransformMode.SwapCentersRotateShape,
        RotationDirection direction = RotationDirection.CounterClockwise,
        IProgress<SwapProgress>? progress = null,
        CancellationToken cancellationToken = default,
        TransformScope scope = TransformScope.Group)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (IsApplied)
            throw new InvalidOperationException("Правка уже применена к этой модели. Откройте файл заново.");

        if (!Report.CanSave)
            throw new InvalidOperationException(Report.BlockingReason ?? "Нет объектов для обработки.");

        if (IfcXySwapper.IsSamePath(SourcePath, outputPath))
            throw new ArgumentException("Файл назначения совпадает с исходным. Исходный файл не перезаписывается.", nameof(outputPath));

        var swapper = new IfcXySwapper();
        swapper.Apply(_model, Report.Items, _usageIndex, mode, direction, scope, progress, cancellationToken);
        IsApplied = true;

        cancellationToken.ThrowIfCancellationRequested();
        swapper.Save(_model, outputPath, SourcePath, progress);

        Report = new SwapReport
        {
            SourcePath = Report.SourcePath,
            Schema = Report.Schema,
            TotalEntities = (int)Math.Min(int.MaxValue, _model.Instances.Count),
            ProxiesFound = Report.ProxiesFound,
            Items = Report.Items,
            Groups = Report.Groups,
            GroupTolerance = Report.GroupTolerance,
        };

        return Report;
    }

    /// <summary>Путь сохранения по умолчанию: <c>&lt;имя&gt;_xy.ifc</c> рядом с исходником.</summary>
    public static string SuggestOutputPath(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        var extension = Path.GetExtension(sourcePath);

        if (string.IsNullOrEmpty(extension) ||
            !extension.Equals(".ifczip", StringComparison.OrdinalIgnoreCase))
        {
            extension = ".ifc";
        }

        return Path.Combine(directory, name + "_xy" + extension);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _model.Dispose();
    }
}
