namespace IfcXySwap.Core.Models;

/// <summary>Стадии длительных операций — для отображения в UI.</summary>
public enum SwapStage
{
    /// <summary>Чтение файла и разбор в модель xBIM.</summary>
    Opening,

    /// <summary>Построение обратного индекса ссылок на точки и размещения.</summary>
    Indexing,

    /// <summary>Обход представлений: габариты и центры геометрии.</summary>
    Measuring,

    /// <summary>Разбор размещений прокси.</summary>
    Analyzing,

    /// <summary>Диагностика структуры файла: размещения, представления, габариты.</summary>
    Probing,

    /// <summary>Правка координат в транзакции.</summary>
    Applying,

    /// <summary>Запись результата на диск.</summary>
    Saving,

    /// <summary>Операция завершена.</summary>
    Done,
}

/// <summary>Единица прогресса, передаваемая через <see cref="IProgress{T}"/>.</summary>
/// <param name="Stage">Текущая стадия.</param>
/// <param name="Percent">Прогресс стадии, 0..100. <c>null</c>, если объём работы неизвестен.</param>
/// <param name="Message">Пояснение для пользователя.</param>
public readonly record struct SwapProgress(SwapStage Stage, int? Percent, string Message)
{
    /// <summary>Человекочитаемое название стадии.</summary>
    public string StageTitle => Stage switch
    {
        SwapStage.Opening => "Открытие файла",
        SwapStage.Indexing => "Индексация ссылок",
        SwapStage.Measuring => "Габариты геометрии",
        SwapStage.Analyzing => "Анализ размещений",
        SwapStage.Probing => "Диагностика структуры",
        SwapStage.Applying => "Применение правки",
        SwapStage.Saving => "Сохранение файла",
        SwapStage.Done => "Готово",
        _ => Stage.ToString(),
    };
}
