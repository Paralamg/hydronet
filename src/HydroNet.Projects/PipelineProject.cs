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
    /// <param name="directory">Папка с файлами <c>topology.json</c>, <c>models.json</c> и другими.</param>
    /// <param name="token">Токен отмены, проверяется между файлами.</param>
    /// <exception cref="ProjectException">В файлах есть ошибки или папка не читается; перечислены все ошибки сразу.</exception>
    /// <exception cref="OperationCanceledException">Чтение отменено.</exception>
    public static PipelineProject Load(string directory, CancellationToken token = default)
    {
        var result = Check(directory, token);
        return result.Project ?? throw new ProjectException(result.Issues);
    }

    /// <summary>Читает и проверяет папку проекта, возвращая все замечания с файлами.</summary>
    /// <param name="directory">Папка с файлами <c>topology.json</c>, <c>models.json</c> и другими.</param>
    /// <param name="token">Токен отмены, проверяется между файлами.</param>
    /// <remarks>
    /// Не бросает исключений из-за отсутствия или содержимого файлов. Физический смысл и связи проверяются, когда все файлы
    /// разобраны и обязательные поля заданы.
    /// </remarks>
    /// <exception cref="OperationCanceledException">Чтение отменено.</exception>
    public static ProjectCheckResult Check(string directory, CancellationToken token = default)
    {
        Guard.IsNotNullOrWhiteSpace(directory);
        return ProjectReader.Read(directory, token);
    }

    /// <summary>Записывает проект в формате, который читает <see cref="Load"/>, без потери точности чисел.</summary>
    /// <param name="directory">Отсутствующая или пустая папка: существующий проект не перезаписывается.</param>
    /// <exception cref="IOException">Папка не пуста или запись не удалась.</exception>
    /// <exception cref="ArgumentException">Имя режима нельзя использовать как имя файла.</exception>
    public void Save(string directory)
    {
        Guard.IsNotNullOrWhiteSpace(directory);
        ProjectWriter.Write(this, directory);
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
