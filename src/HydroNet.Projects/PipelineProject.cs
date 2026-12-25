using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects;

/// <summary>Проверенное описание трубопровода с режимами работы. Вход в библиотеку.</summary>
public sealed class PipelineProject
{
    /// <summary>Проверяет описание, собранное в коде.</summary>
    /// <param name="description">Описание трубопровода в СИ.</param>
    /// <param name="regimes">Режимы работы.</param>
    /// <exception cref="ProjectException">Описание содержит ошибки; перечислены все сразу.</exception>
    public PipelineProject(PipelineDescription description, IReadOnlyList<OperatingRegime> regimes)
    {
        Guard.IsNotNull(description);
        Guard.IsNotNull(regimes);
        var issues = DescriptionValidator.Validate(description, regimes);
        if (issues.Any(issue => issue.Severity == IssueSeverity.Error))
            throw new ProjectException(issues);

        Description = description;
        Regimes = regimes;
        Warnings = issues;
    }

    /// <summary>Описание трубопровода.</summary>
    public PipelineDescription Description { get; }

    /// <summary>Режимы работы.</summary>
    public IReadOnlyList<OperatingRegime> Regimes { get; }

    /// <summary>Предупреждения проверки.</summary>
    public IReadOnlyList<ProjectIssue> Warnings { get; }
}
