namespace HydroNet.Projects.Validation;

/// <summary>Важность замечания.</summary>
public enum IssueSeverity
{
    /// <summary>Расчёт возможен, но описание стоит проверить.</summary>
    Warning,

    /// <summary>Расчёт невозможен.</summary>
    Error
}

/// <summary>Замечание к описанию трубопровода.</summary>
/// <param name="Severity">Важность.</param>
/// <param name="Message">Текст на русском.</param>
/// <param name="Object">Имя объекта или <see langword="null"/>.</param>
/// <param name="File">Файл относительно папки проекта; <see langword="null"/>, если описание собрано в коде.</param>
/// <param name="Line">Номер строки, начиная с 1, или <see langword="null"/>.</param>
public sealed record ProjectIssue(IssueSeverity Severity, string Message, string? Object = null, string? File = null,
    int? Line = null)
{
    /// <summary>Строка вида <c>схема.yaml:8: НПС-1 – НПС-2: сообщение</c>; отсутствующие части пропускаются.</summary>
    public override string ToString()
    {
        var place = File is null ? "" : Line is { } line ? $"{File}:{line}: " : $"{File}: ";
        var name = Object is null ? "" : $"{Object}: ";
        var warning = Severity == IssueSeverity.Warning ? "предупреждение: " : "";
        return $"{place}{name}{warning}{Message}";
    }
}
