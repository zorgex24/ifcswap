using System.Windows;
using System.Windows.Threading;
using IfcXySwap.App.Services;
using IfcXySwap.App.ViewModels;
using IfcXySwap.Core.Services;

namespace IfcXySwap.App;

/// <summary>Точка входа приложения.</summary>
public partial class App : Application
{
    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Крупные файлы xBIM переводит на Esent-хранилище — модель не держится целиком в памяти.
        IfcModelProviders.EnsureConfigured();

        DispatcherUnhandledException += OnUnhandledException;

        var window = new MainWindow(new MainViewModel(new DialogService()));
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// Последний рубеж: любое необработанное исключение показывается пользователю,
    /// приложение при этом не закрывается.
    /// </summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        MessageBox.Show(
            $"{e.Exception.Message}\n\n{e.Exception}",
            "Непредвиденная ошибка",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
