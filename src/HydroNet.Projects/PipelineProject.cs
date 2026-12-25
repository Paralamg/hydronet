using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Description;
using HydroNet.Projects.Files;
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

    private PipelineProject(PipelineDescription description, IReadOnlyList<OperatingRegime> regimes,
        IReadOnlyList<ProjectIssue> warnings)
    {
        Description = description;
        Regimes = regimes;
        Warnings = warnings;
    }

    /// <summary>Читает и проверяет папку проекта.</summary>
    /// <param name="directory">Папка с файлами <c>схема.yaml</c>, <c>нефти.yaml</c> и другими.</param>
    /// <exception cref="ProjectException">В файлах есть ошибки или папка не читается; перечислены все ошибки сразу.</exception>
    public static PipelineProject Load(string directory)
    {
        var result = Check(directory);
        return result.Project ?? throw new ProjectException(result.Issues);
    }

    /// <summary>Читает и проверяет папку проекта, возвращая все замечания с файлами и строками.</summary>
    /// <param name="directory">Папка с файлами <c>схема.yaml</c>, <c>нефти.yaml</c> и другими.</param>
    /// <remarks>Не бросает исключений из-за отсутствия или содержимого файлов.</remarks>
    public static ProjectCheckResult Check(string directory)
    {
        Guard.IsNotNullOrWhiteSpace(directory);
        return ProjectReader.Read(directory);
    }

    // The reader has already validated the description and located its issues.
    internal static PipelineProject FromChecked(PipelineDescription description, IReadOnlyList<OperatingRegime> regimes,
        IReadOnlyList<ProjectIssue> warnings) => new(description, regimes, warnings);

    /// <summary>Описание трубопровода.</summary>
    public PipelineDescription Description { get; }

    /// <summary>Режимы работы.</summary>
    public IReadOnlyList<OperatingRegime> Regimes { get; }

    /// <summary>Предупреждения проверки.</summary>
    public IReadOnlyList<ProjectIssue> Warnings { get; }
}
