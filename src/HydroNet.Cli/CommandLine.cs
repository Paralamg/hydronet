using HydroNet.Calibration.Archive;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Validation;

namespace HydroNet.Cli;

/// <summary>Команды <c>hydronet</c>: разбор ключей, печать, запись отчётов и код завершения.</summary>
public static class CommandLine
{
    private const int Success = 0, DataError = 1, CalculationFailed = 2;
    private const string RegimeKey = "--regime", ReportKey = "--report", DataKey = "--data", FromKey = "--from", ToKey = "--to";

    private static readonly Dictionary<string, string[]> KeysOfCommands = new()
    {
        ["check"] = [ReportKey], ["steady"] = [RegimeKey, ReportKey], ["archive"] = [DataKey, FromKey, ToKey, ReportKey]
    };

    private const string Usage = """
        hydronet check <папка> [--report <папка>]                   проверить файлы проекта
        hydronet steady <папка> --regime <имя> [--report <папка>]    стационарный расчёт
        hydronet archive <папка> --data <файл> [--from <время>] [--to <время>] [--report <папка>]
                                                                    проверить архив измерений

        Время задаётся со смещением: 2026-08-01T00:00:00Z или 2026-08-01T03:00:00+03:00.
        Отчёты по умолчанию пишутся в <папка>/reports.
        Код завершения: 0 — успех, 1 — ошибка данных, 2 — расчёт не выполнен или команда прервана.
        """;

    /// <summary>Выполняет команду.</summary>
    /// <param name="args">Аргументы командной строки без имени программы.</param>
    /// <param name="output">Вывод результата.</param>
    /// <param name="error">Вывод ошибок.</param>
    /// <param name="token">Токен отмены.</param>
    /// <returns>0 — успех, 1 — ошибка данных или ключей, 2 — расчёт не выполнен или команда прервана.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["--help" or "-h"])
        {
            output.WriteLine(Usage);
            return Success;
        }

        if (!TryParse(args, out var arguments, out var reason))
        {
            error.WriteLine(reason);
            error.WriteLine();
            error.WriteLine(Usage);
            return DataError;
        }

        try
        {
            return arguments.Command switch
            {
                "steady" => Steady(arguments, output, error, token),
                "archive" => Archive(arguments, output, error, token),
                _ => Check(arguments, output, error, token)
            };
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Выполнение прервано.");
            return CalculationFailed;
        }
    }

    private static int Check(Arguments arguments, TextWriter output, TextWriter error, CancellationToken token)
    {
        var result = PipelineProject.Check(arguments.Project, token);
        foreach (var issue in result.Issues)
            output.WriteLine(issue);
        output.WriteLine(CheckReport.Summary(result));

        // The default report folder must not create a mistyped project folder.
        var isWritten = (arguments[ReportKey] is null && !Directory.Exists(arguments.Project)) ||
                        WriteReports(arguments, "check", CheckReport.ToMarkdown(result), CheckReport.ToJson(result), output, error);
        return result.Project is not null && isWritten ? Success : DataError;
    }

    private static int Steady(Arguments arguments, TextWriter output, TextWriter error, CancellationToken token)
    {
        SteadyResult result;
        try
        {
            result = SteadyCalculation.Run(PipelineProject.Load(arguments.Project, token), arguments[RegimeKey]!,
                token: token);
        }
        catch (Exception failure) when (failure is ProjectException or ArgumentException)
        {
            error.WriteLine(failure.Message);
            return DataError;
        }
        catch (SteadyCalculationException failure)
        {
            error.WriteLine(failure.Message);
            return CalculationFailed;
        }

        var markdown = SteadyReport.ToMarkdown(result);
        output.WriteLine(markdown);
        return WriteReports(arguments, $"steady-{result.Regime}", markdown, SteadyReport.ToJson(result), output, error)
            ? Success
            : DataError;
    }

    private static int Archive(Arguments arguments, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (!TryParseTime(FromKey, out var from) || !TryParseTime(ToKey, out var to))
            return DataError;

        ArchiveCheckResult result;
        try
        {
            var project = PipelineProject.Load(arguments.Project, token);
            result = ArchiveCheck.RunAsync(project, new CsvMeasurementSource(arguments[DataKey]!), from, to,
                ArchiveSettings.Load(arguments.Project), new ProgressWriter(error), token).GetAwaiter().GetResult();
        }
        catch (Exception failure) when (failure is ProjectException or MeasurementException or ArgumentException)
        {
            error.WriteLine(failure.Message);
            return DataError;
        }

        var markdown = ArchiveReport.ToMarkdown(result);
        output.WriteLine(markdown);
        // The name differs from the settings file archive.json, which the project folder may contain.
        return WriteReports(arguments, "archive-report", markdown, ArchiveReport.ToJson(result), output, error) ? Success : DataError;

        bool TryParseTime(string key, out DateTime? time)
        {
            time = null;
            if (arguments[key] is not { } text)
                return true;
            if (UtcTime.TryParse(text, out var value))
            {
                time = value;
                return true;
            }

            error.WriteLine($"Ключ «{key}»: время «{text}» записано неверно, пример: 2026-08-01T00:00:00Z.");
            return false;
        }
    }

    private static bool WriteReports(Arguments arguments, string name, string markdown, string json, TextWriter output,
        TextWriter error)
    {
        var folder = arguments[ReportKey] ?? Path.Combine(arguments.Project, "reports");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".md"), markdown);
            File.WriteAllText(Path.Combine(folder, name + ".json"), json);
            output.WriteLine($"Отчёты: {Path.Combine(folder, name)}.md, .json");
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException
                                            or NotSupportedException)
        {
            error.WriteLine($"Не удалось записать отчёты в «{folder}»: {failure.Message}");
            return false;
        }
    }

    private static bool TryParse(string[] args, out Arguments arguments, out string reason)
    {
        arguments = new Arguments("", "", []);
        if (args.Length == 0)
            return Fail("Команда не задана.", out reason);
        var command = args[0];
        if (!KeysOfCommands.TryGetValue(command, out var allowed))
            return Fail($"Неизвестная команда «{command}».", out reason);

        string? project = null;
        var keys = new Dictionary<string, string>();
        for (var i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (!key.StartsWith("--"))
            {
                if (project is not null)
                    return Fail($"Лишний аргумент «{key}».", out reason);
                project = key;
                continue;
            }

            if (!allowed.Contains(key))
                return Fail($"Неизвестный ключ «{key}» команды {command}.", out reason);
            if (i + 1 == args.Length || args[i + 1].StartsWith("--") || args[i + 1].Length == 0)
                return Fail($"Не задано значение ключа «{key}».", out reason);
            if (!keys.TryAdd(key, args[++i]))
                return Fail($"Ключ «{key}» задан дважды.", out reason);
        }

        if (string.IsNullOrWhiteSpace(project))
            return Fail("Не задана папка проекта.", out reason);
        var required = command switch { "steady" => RegimeKey, "archive" => DataKey, _ => null };
        if (required is not null && !keys.ContainsKey(required))
            return Fail($"Не задан ключ «{required}».", out reason);

        arguments = new Arguments(command, project, keys);
        reason = "";
        return true;
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }

    private sealed record Arguments(string Command, string Project, Dictionary<string, string> Keys)
    {
        public string? this[string key] => Keys.GetValueOrDefault(key);
    }

    /// <summary>Prints progress to the error output, so that the result stays clean.</summary>
    private sealed class ProgressWriter(TextWriter error) : IProgress<ArchiveProgress>
    {
        private const long Step = 10_000_000;

        public void Report(ArchiveProgress value)
        {
            if (value.SampleCount % Step == 0)
                error.WriteLine($"Прочитано измерений: {value.SampleCount / 1_000_000} млн, до {value.Time:yyyy-MM-dd HH:mm} UTC");
        }
    }
}
