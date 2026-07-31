using System.ComponentModel;
using System.IO;
using System.Windows;
using IfcXySwap.App.ViewModels;

namespace IfcXySwap.App;

/// <summary>
/// Главное окно. Логика в <see cref="MainViewModel"/>; здесь — только то,
/// что требует прямого доступа к событиям WPF: drag &amp; drop и закрытие окна.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly string[] SupportedExtensions = [".ifc", ".ifczip"];

    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = _viewModel;
    }

    /// <summary>Разрешаем перетаскивание только для поддерживаемых файлов.</summary>
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>Открыть перетащенный файл.</summary>
    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;

        if (TryGetDroppedFile(e) is not { } path)
            return;

        await _viewModel.LoadFileAsync(path);
    }

    /// <summary>Освободить модель и закрытые файлы при выходе.</summary>
    private void OnClosing(object sender, CancelEventArgs e) => _viewModel.Dispose();

    /// <summary>Первый подходящий IFC-файл среди перетащенных, иначе <c>null</c>.</summary>
    private static string? TryGetDroppedFile(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return null;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return null;

        return paths.FirstOrDefault(path =>
            File.Exists(path) &&
            SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
    }
}
