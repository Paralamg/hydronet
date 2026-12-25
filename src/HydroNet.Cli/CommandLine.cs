using System.Text;
using HydroNet.Projects;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Validation;

namespace HydroNet.Cli;

/// <summary>Команды <c>hydronet</c>: разбор ключей, печать, запись отчётов и код завершения.</summary>
public static class CommandLine
{
    private const int Success = 0, DataError = 1, CalculationFailed = 2;
    private const string RegimeKey = "--режим", ReportKey = "--отчёт";

    private const string Usage = """
        hydronet check <папка> [--отчёт <папка>]                   проверить файлы проекта
        hydronet steady <папка> --режим <имя> [--отчёт <папка>]    стационарный расчёт

        Отчёты по умолчанию пишутся в <папка>/отчёты.
        Код завершения: 0 — успех, 1 — ошибка данных, 2 — расчёт не выполнен.
        """;

    /// <summary>Выполняет команду.</summary>
    /// <param name="args">Аргументы командной строки без имени программы.</param>
    /// <param name="output">Вывод результата.</param>
    /// <param name="error">Вывод ошибок.</param>
    /// <param name="token">Токен отмены расчёта.</param>
    /// <returns>0 — успех, 1 — ошибка данных или ключей, 2 — расчёт не выполнен или прерван.</returns>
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
            return arguments.Regime is { } regime
                ? Steady(arguments, regime, output, error, token)
                : Check(arguments, output, error);
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Расчёт прерван.");
            return CalculationFailed;
        }
    }

    private static int Check(Arguments arguments, TextWriter output, TextWriter error)
    {
        var result = PipelineProject.Check(arguments.Project);
        foreach (var issue in result.Issues)
            output.WriteLine(issue);
        output.WriteLine(CheckReport.Summary(result));

        // The default report folder must not create a mistyped project folder.
        var isWritten = (arguments.Report is null && !Directory.Exists(arguments.Project)) ||
                        WriteReports(arguments, "check", CheckReport.ToMarkdown(result), CheckReport.ToJson(result), output, error);
        return result.Project is not null && isWritten ? Success : DataError;
    }

    private static int Steady(Arguments arguments, string regime, TextWriter output, TextWriter error, CancellationToken token)
    {
        SteadyResult result;
        try
        {
            result = SteadyCalculation.Run(PipelineProject.Load(arguments.Project), regime, token: token);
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

    private static bool WriteReports(Arguments arguments, string name, string markdown, string json, TextWriter output,
        TextWriter error)
    {
        var folder = arguments.Report ?? Path.Combine(arguments.Project, "отчёты");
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
        arguments = new Arguments("", null, null);
        if (args is not [("check" or "steady") and var command, ..])
            return Fail(args.Length == 0 ? "Команда не задана." : $"Неизвестная команда «{args[0]}».", out reason);

        string? project = null, regime = null, report = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--"))
            {
                if (project is not null)
                    return Fail($"Лишний аргумент «{args[i]}».", out reason);
                project = args[i];
                continue;
            }

            // The terminal may pass Unicode form D; ё is often typed as е.
            var key = args[i].Normalize(NormalizationForm.FormC).Replace("отчет", "отчёт");
            if (key != ReportKey && !(key == RegimeKey && command == "steady"))
                return Fail($"Неизвестный ключ «{args[i]}» команды {command}.", out reason);
            if (i + 1 == args.Length || args[i + 1].StartsWith("--") || args[i + 1].Length == 0)
                return Fail($"Не задано значение ключа «{key}».", out reason);
            if ((key == ReportKey ? report : regime) is not null)
                return Fail($"Ключ «{key}» задан дважды.", out reason);
            i++;
            if (key == ReportKey)
                report = args[i];
            else
                regime = args[i];
        }

        if (string.IsNullOrWhiteSpace(project))
            return Fail("Не задана папка проекта.", out reason);
        if (command == "steady" && regime is null)
            return Fail($"Не задан ключ «{RegimeKey}».", out reason);

        arguments = new Arguments(project, regime, report);
        reason = "";
        return true;
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }

    /// <summary>Parsed keys. A regime means the command steady.</summary>
    private sealed record Arguments(string Project, string? Regime, string? Report);
}
