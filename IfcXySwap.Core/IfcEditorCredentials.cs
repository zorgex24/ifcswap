using Xbim.Ifc;

namespace IfcXySwap.Core;

/// <summary>
/// Реквизиты приложения для <c>IfcOwnerHistory</c>. Без них xBIM некорректно
/// отрабатывает правку истории владения при сохранении.
/// </summary>
public static class IfcEditorCredentials
{
    /// <summary>Полное имя приложения.</summary>
    public const string ApplicationFullName = "IfcXySwap";

    /// <summary>Идентификатор приложения.</summary>
    public const string ApplicationIdentifier = "IfcXySwap";

    /// <summary>Разработчик приложения.</summary>
    public const string ApplicationDevelopersName = "IfcXySwap";

    /// <summary>Организация редактора.</summary>
    public const string EditorsOrganisationName = "IfcXySwap";

    /// <summary>Версия приложения.</summary>
    public static string ApplicationVersion { get; } =
        typeof(IfcEditorCredentials).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    /// <summary>Собрать реквизиты для открытия и сохранения модели.</summary>
    public static XbimEditorCredentials Create() => new()
    {
        ApplicationFullName = ApplicationFullName,
        ApplicationIdentifier = ApplicationIdentifier,
        ApplicationDevelopersName = ApplicationDevelopersName,
        ApplicationVersion = ApplicationVersion,
        EditorsOrganisationName = EditorsOrganisationName,
    };
}
