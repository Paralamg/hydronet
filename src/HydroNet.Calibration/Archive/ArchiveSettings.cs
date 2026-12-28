using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Validation;

namespace HydroNet.Calibration.Archive;

/// <summary>Состояние данных, от лучшего к худшему.</summary>
public enum DataStatus
{
    /// <summary>Пригодны.</summary>
    Good,

    /// <summary>Сомнительны.</summary>
    Doubtful,

    /// <summary>Исключены.</summary>
    Excluded
}

/// <summary>Коды признака качества SCADA. Сравниваются как текст с учётом регистра.</summary>
/// <param name="Good">Хорошие.</param>
/// <param name="Uncertain">Сомнительные.</param>
/// <param name="Bad">Плохие.</param>
public sealed record QualityCodes(IReadOnlySet<string> Good, IReadOnlySet<string> Uncertain, IReadOnlySet<string> Bad);

/// <summary>Решение инженера о данных точки. Сильнее любой проверки.</summary>
/// <param name="DataPoint">Номер точки данных.</param>
/// <param name="From">Начало UTC, включительно.</param>
/// <param name="To">Конец UTC, не включительно.</param>
/// <param name="Status">Состояние.</param>
/// <param name="Comment">Пояснение или <see langword="null"/>.</param>
public sealed record StatusOverride(long DataPoint, DateTime From, DateTime To, DataStatus Status, string? Comment = null);

/// <summary>Настройки проверки архива.</summary>
/// <param name="Quality">
/// Коды качества. <see langword="null"/> — не описаны: признак не влияет на состояние, отчёт перечисляет встреченные коды.
/// </param>
/// <param name="Overrides">Решения инженера. Решения одной точки не должны пересекаться.</param>
/// <param name="Thresholds">Пороги.</param>
public sealed record ArchiveSettings(QualityCodes? Quality, IReadOnlyList<StatusOverride> Overrides, CheckThresholds Thresholds)
{
    /// <summary>Коды не описаны, решений нет, пороги по умолчанию.</summary>
    public static ArchiveSettings Default { get; } = new(null, [], new CheckThresholds());

    /// <summary>Читает <c>archive.json</c> из папки проекта.</summary>
    /// <param name="projectDirectory">Папка проекта.</param>
    /// <returns><see cref="Default"/>, если файла нет. Пороги всегда по умолчанию.</returns>
    /// <exception cref="ProjectException">Файл содержит ошибки.</exception>
    public static ArchiveSettings Load(string projectDirectory)
    {
        Guard.IsNotNullOrWhiteSpace(projectDirectory);
        return ArchiveSettingsReader.Read(projectDirectory);
    }

    /// <summary>Finds contradictions: they are possible in settings from a file and from code alike.</summary>
    internal IEnumerable<string> FindErrors()
    {
        if (Quality is { } codes)
            foreach (var code in codes.Good.Intersect(codes.Uncertain).Concat(codes.Good.Intersect(codes.Bad))
                         .Concat(codes.Uncertain.Intersect(codes.Bad)).Distinct())
                yield return $"quality: код «{code}» указан в нескольких списках";

        foreach (var item in Overrides.Where(item => item.From >= item.To))
            yield return $"overrides: {Label.DataPoint(item.DataPoint)}: from должно быть раньше to";
        foreach (var items in Overrides.Where(item => item.From < item.To).GroupBy(item => item.DataPoint))
        {
            var sorted = items.OrderBy(item => item.From).ToArray();
            if (sorted.Zip(sorted.Skip(1)).Any(pair => pair.First.To > pair.Second.From))
                yield return $"overrides: {Label.DataPoint(items.Key)}: решения пересекаются по времени";
        }
    }
}
