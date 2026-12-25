using CommunityToolkit.Diagnostics;

namespace HydroNet.Projects.Validation;

/// <summary>Описание трубопровода содержит ошибки.</summary>
public sealed class ProjectException : Exception
{
    /// <summary>Создаёт исключение со всеми замечаниями; ошибки перечисляются в <see cref="Exception.Message"/>.</summary>
    /// <param name="issues">Замечания, среди которых есть хотя бы одна ошибка.</param>
    public ProjectException(IReadOnlyList<ProjectIssue> issues) : base(Describe(issues)) => Issues = issues;

    /// <summary>Все замечания, включая предупреждения.</summary>
    public IReadOnlyList<ProjectIssue> Issues { get; }

    private static string Describe(IReadOnlyList<ProjectIssue> issues)
    {
        Guard.IsNotNull(issues);
        return "Описание трубопровода содержит ошибки." + string.Concat(issues
            .Where(issue => issue.Severity == IssueSeverity.Error)
            .Select(issue => Environment.NewLine + issue));
    }
}
