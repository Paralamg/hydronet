using HydroNet.Projects.Validation;

namespace HydroNet.Projects;

/// <summary>Результат проверки папки проекта.</summary>
/// <param name="Project">Проект или <see langword="null"/>, если есть хотя бы одна ошибка.</param>
/// <param name="Issues">Все ошибки и предупреждения.</param>
public sealed record ProjectCheckResult(PipelineProject? Project, IReadOnlyList<ProjectIssue> Issues);
