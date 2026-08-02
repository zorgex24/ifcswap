namespace IfcXySwap.App.Services;

/// <summary>
/// Диалоги окружения. Вынесены за модель представления, чтобы та не зависела от WPF напрямую.
/// </summary>
public interface IDialogService
{
    /// <summary>Выбор исходного IFC-файла. Возвращает <c>null</c>, если пользователь отменил выбор.</summary>
    string? PickIfcFile();

    /// <summary>Выбор пути сохранения результата.</summary>
    string? PickOutputFile(string suggestedPath);

    /// <summary>Выбор пути сохранения CSV-отчёта.</summary>
    string? PickCsvFile(string suggestedPath);

    /// <summary>Запрос подтверждения. <c>true</c> — пользователь согласился.</summary>
    bool Confirm(string title, string message);

    /// <summary>Информационное сообщение.</summary>
    void ShowInfo(string title, string message);

    /// <summary>
    /// Показать длинный текст в отдельном окне с возможностью выгрузить его в файл —
    /// для отчёта диагностики.
    /// </summary>
    void ShowText(string title, string content, string suggestedFileName);
}
