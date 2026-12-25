using System.Text;
using System.Text.Json;
using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects;

/// <summary>Отчёты о проверке папки проекта.</summary>
public static class CheckReport
{
    /// <summary>Отчёт для чтения: Markdown с итогом и списком замечаний.</summary>
    /// <param name="r">Результат <see cref="PipelineProject.Check"/>.</param>
    public static string ToMarkdown(ProjectCheckResult r)
    {
        Guard.IsNotNull(r);
        var text = new StringBuilder($"# Проверка проекта\n\n{Summary(r)}\n");
        List(text, "Ошибки", r.Issues.Where(issue => issue.Severity == IssueSeverity.Error));
        List(text, "Предупреждения", r.Issues.Where(issue => issue.Severity == IssueSeverity.Warning));
        return text.ToString();
    }

    /// <summary>Отчёт для программ: JSON с номером версии формата <c>version</c>, итогом <c>is_valid</c> и замечаниями.</summary>
    /// <param name="r">Результат <see cref="PipelineProject.Check"/>.</param>
    public static string ToJson(ProjectCheckResult r)
    {
        Guard.IsNotNull(r);
        return JsonSerializer.Serialize(new { Version = 1, IsValid = r.Project is not null, r.Issues }, ReportJson.Options);
    }

    /// <summary>Итог одной строкой: число объектов проекта или число ошибок.</summary>
    /// <param name="r">Результат <see cref="PipelineProject.Check"/>.</param>
    public static string Summary(ProjectCheckResult r)
    {
        Guard.IsNotNull(r);
        var warnings = r.Issues.Count(issue => issue.Severity == IssueSeverity.Warning);
        return r.Project is { Description: var description, Regimes: var regimes }
            ? $"Ошибок нет, предупреждения: {warnings}; узлы: {description.Nodes.Count}, трубы: {description.Pipes.Count}, " +
              $"оборудование: {description.Equipment.Count}, нефти: {description.Oils.Count}, " +
              $"точки данных: {description.DataPoints.Count}, режимы: {regimes.Count}."
            : $"Ошибки: {r.Issues.Count - warnings}, предупреждения: {warnings}.";
    }

    private static void List(StringBuilder text, string title, IEnumerable<ProjectIssue> issues)
    {
        var lines = issues.Select(issue => $"- {issue}\n").ToArray();
        if (lines.Length > 0)
            text.Append($"\n## {title}\n\n{string.Concat(lines)}");
    }
}
