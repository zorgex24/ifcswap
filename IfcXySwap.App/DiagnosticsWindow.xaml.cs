using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace IfcXySwap.App;

/// <summary>Окно с текстом диагностики: просмотр, копирование и выгрузка в файл.</summary>
public partial class DiagnosticsWindow : Window
{
    private readonly string _suggestedFileName;

    public DiagnosticsWindow(string title, string content, string suggestedFileName)
    {
        InitializeComponent();

        Title = title;
        ReportText.Text = content;
        _suggestedFileName = suggestedFileName;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ReportText.Text);
            StatusText.Text = "Скопировано в буфер обмена.";
        }
        catch (Exception ex)
        {
            // Буфер обмена может быть занят другим процессом — это не повод падать.
            StatusText.Text = $"Не удалось скопировать: {ex.Message}";
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Куда сохранить диагностику",
            Filter = "Текстовый файл (*.txt)|*.txt|Все файлы (*.*)|*.*",
            DefaultExt = ".txt",
            FileName = Path.GetFileName(_suggestedFileName),
            OverwritePrompt = true,
        };

        var directory = Path.GetDirectoryName(_suggestedFileName);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            dialog.InitialDirectory = directory;

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            // UTF-8 с BOM — чтобы «Блокнот» не портил кириллицу.
            File.WriteAllText(dialog.FileName, ReportText.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusText.Text = $"Сохранено: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось сохранить: {ex.Message}";
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
