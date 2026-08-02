using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace IfcXySwap.App.Services;

/// <summary>Диалоги Windows.</summary>
public sealed class DialogService : IDialogService
{
    private const string IfcFilter = "IFC-файлы (*.ifc;*.ifczip)|*.ifc;*.ifczip|Все файлы (*.*)|*.*";
    private const string CsvFilter = "CSV (*.csv)|*.csv|Все файлы (*.*)|*.*";

    /// <inheritdoc />
    public string? PickIfcFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите IFC-файл",
            Filter = IfcFilter,
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public string? PickOutputFile(string suggestedPath) =>
        PickSaveTarget("Куда сохранить результат", IfcFilter, ".ifc", suggestedPath);

    /// <inheritdoc />
    public string? PickCsvFile(string suggestedPath) =>
        PickSaveTarget("Куда сохранить отчёт", CsvFilter, ".csv", suggestedPath);

    /// <inheritdoc />
    public bool Confirm(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    /// <inheritdoc />
    public void ShowInfo(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    /// <inheritdoc />
    public void ShowText(string title, string content, string suggestedFileName)
    {
        var window = new DiagnosticsWindow(title, content, suggestedFileName)
        {
            Owner = Application.Current?.MainWindow,
        };

        window.ShowDialog();
    }

    private static string? PickSaveTarget(string title, string filter, string defaultExtension, string suggestedPath)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            DefaultExt = defaultExtension,
            OverwritePrompt = true,
        };

        if (!string.IsNullOrWhiteSpace(suggestedPath))
        {
            dialog.FileName = Path.GetFileName(suggestedPath);
            var directory = Path.GetDirectoryName(suggestedPath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                dialog.InitialDirectory = directory;
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
