using Xbim.Common.Configuration;

namespace IfcXySwap.Core.Services;

/// <summary>
/// Настройка хранилища моделей xBIM.
/// </summary>
public static class IfcModelProviders
{
    private static readonly object SyncRoot = new();
    private static bool _configured;

    /// <summary>
    /// Включить эвристический провайдер: небольшие файлы разбираются в память,
    /// крупные — в Esent-базу на диске, чтобы модель не держалась целиком в памяти.
    /// Вызов идемпотентен и потокобезопасен.
    /// </summary>
    public static void EnsureConfigured()
    {
        if (_configured)
            return;

        lock (SyncRoot)
        {
            if (_configured)
                return;

            // Настраивать контейнер можно только до первого обращения к нему.
            // Если xBIM уже собрал провайдер (например, модель открывали раньше),
            // остаёмся на текущей конфигурации.
            if (!XbimServices.Current.IsBuilt)
                XbimServices.Current.ConfigureServices(services => services.AddXbimToolkit(options => options.AddHeuristicModel()));

            _configured = true;
        }
    }
}
