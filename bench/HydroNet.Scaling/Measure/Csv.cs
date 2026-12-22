using System.Globalization;
using System.Text;
using HydroNet.Scaling.Networks;

namespace HydroNet.Scaling.Measure;

/// <summary>Запись результатов стенда в CSV с инвариантной культурой.</summary>
public static class Csv
{
    private static readonly string[] Header =
    [
        "series", "network", "size", "dx", "batches", "threads", "interval", "seed", "repeat", "nodes", "arcs",
        "pipes", "stations", "pumps", "closedValves", "rings", "pipeLengthKm", "points", "steadyMs",
        "steadyIterations", "initializeMs", "publicStepMsPerModelSecond", "nsPerPointUpdate", "newtonPerInnerStep",
        "linearSolvesPerInnerStep", "blockCount", "largestBlock", "nonZeros", "prepareMs", "hydraulicMs",
        "completeMs", "writeMs", "transportMs", "evaluateMs", "linearizeMs", "assembleMs", "luMs", "correctMs",
        "structureMs", "snapshotMs", "stagesValid", "peakWorkingSetMb", "allocatedBytesPerModelSecond", "checksum",
        "skipReason"
    ];

    /// <summary>
    /// Перезаписывает <c>raw.csv</c> (по строке на повтор) и <c>summary.csv</c> (по строке на точку: медианы или
    /// причина пропуска).
    /// </summary>
    /// <param name="directory">Каталог результатов; создаётся при необходимости.</param>
    /// <param name="raw">Повторы с номерами от 0.</param>
    /// <param name="outcomes">Итоги точек.</param>
    public static void Write(string directory, IReadOnlyList<(int Repeat, RunResult Result)> raw,
        IReadOnlyList<PointOutcome> outcomes)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllLines(Path.Combine(directory, "raw.csv"),
            raw.Select(r => Line(r.Result.Spec, r.Repeat, r.Result, null)).Prepend(string.Join(',', Header)));
        File.WriteAllLines(Path.Combine(directory, "summary.csv"),
            outcomes.Select(o => Line(o.Spec, null, o.Median, o.SkipReason)).Prepend(string.Join(',', Header)));
    }

    /// <summary>Читает результаты, записанные <see cref="Write"/>.</summary>
    /// <param name="directory">Каталог результатов.</param>
    /// <returns>Повторы и итоги точек; пустые списки для отсутствующих файлов.</returns>
    /// <exception cref="InvalidDataException">Заголовок файла не совпадает с текущим форматом.</exception>
    public static (IReadOnlyList<(int Repeat, RunResult Result)> Raw, IReadOnlyList<PointOutcome> Outcomes) Read(
        string directory)
    {
        var raw = Rows(Path.Combine(directory, "raw.csv"))
            .Select(row => (int.Parse(row["repeat"], CultureInfo.InvariantCulture), Result(row))).ToList();
        var outcomes = Rows(Path.Combine(directory, "summary.csv"))
            .Select(row => row["points"].Length == 0
                ? new PointOutcome(Spec(row), null, row["skipReason"])
                : new PointOutcome(Spec(row), Result(row), null))
            .ToList();
        return (raw, outcomes);
    }

    /// <summary>
    /// Объединяет прежние результаты каталога с новыми: ряды, у которых есть новые точки, заменяются целиком,
    /// остальные сохраняются.
    /// </summary>
    /// <param name="previous">Прежнее содержимое каталога.</param>
    /// <param name="raw">Новые повторы.</param>
    /// <param name="outcomes">Новые итоги точек.</param>
    /// <returns>Объединённые повторы и итоги, упорядоченные по рядам.</returns>
    public static (IReadOnlyList<(int Repeat, RunResult Result)> Raw, IReadOnlyList<PointOutcome> Outcomes) Merge(
        (IReadOnlyList<(int Repeat, RunResult Result)> Raw, IReadOnlyList<PointOutcome> Outcomes) previous,
        IReadOnlyList<(int Repeat, RunResult Result)> raw, IReadOnlyList<PointOutcome> outcomes)
    {
        var rerun = outcomes.Select(o => o.Spec.Series).ToHashSet();
        // Both sorts are stable, so points keep their order within a series.
        return (previous.Raw.Where(r => !rerun.Contains(r.Result.Spec.Series)).Concat(raw)
                .OrderBy(r => Order(r.Result.Spec.Series)).ToList(),
            previous.Outcomes.Where(o => !rerun.Contains(o.Spec.Series)).Concat(outcomes)
                .OrderBy(o => Order(o.Spec.Series)).ToList());
    }

    private static int Order(string series) => Array.IndexOf(SeriesPlan.All, series);

    private static IEnumerable<Dictionary<string, string>> Rows(string path)
    {
        if (!File.Exists(path))
            return [];
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0 || lines[0] != string.Join(',', Header))
            throw new InvalidDataException($"Неизвестный формат '{path}': укажите другой каталог результатов.");
        return lines.Skip(1).Select(line => Header.Zip(Split(line)).ToDictionary(p => p.First, p => p.Second));
    }

    // The inverse of Field; values never span lines.
    private static List<string> Split(string line)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var symbol = line[i];
            if (quoted && symbol == '"' && i + 1 < line.Length && line[i + 1] == '"')
                field.Append(line[++i]);
            else if (symbol == '"')
                quoted = !quoted;
            else if (symbol == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
                field.Append(symbol);
        }
        fields.Add(field.ToString());
        return fields;
    }

    private static RunSpec Spec(Dictionary<string, string> row) => new(row["series"], row["network"],
        Int(row, "size"), Number(row, "dx"), bool.Parse(row["batches"]), Int(row, "threads"), Number(row, "interval"),
        Int(row, "seed"));

    private static RunResult Result(Dictionary<string, string> row)
    {
        var stats = new NetworkStats(Int(row, "nodes"), Int(row, "arcs"), Int(row, "pipes"), Int(row, "stations"),
            Int(row, "pumps"), Int(row, "closedValves"), Int(row, "rings"), Number(row, "pipeLengthKm"));
        var stages = row["prepareMs"].Length == 0
            ? null
            : new StageTimes(Number(row, "prepareMs"), Number(row, "hydraulicMs"), Number(row, "completeMs"),
                Number(row, "writeMs"), Number(row, "transportMs"), Number(row, "evaluateMs"),
                Number(row, "linearizeMs"), Number(row, "assembleMs"), Number(row, "luMs"), Number(row, "correctMs"),
                Number(row, "structureMs"), Number(row, "snapshotMs"));
        return new RunResult(Spec(row), stats, long.Parse(row["points"], CultureInfo.InvariantCulture),
            Number(row, "steadyMs"), Int(row, "steadyIterations"), Number(row, "initializeMs"),
            Number(row, "publicStepMsPerModelSecond"), Number(row, "nsPerPointUpdate"),
            Number(row, "newtonPerInnerStep"), Number(row, "linearSolvesPerInnerStep"), Int(row, "blockCount"),
            Int(row, "largestBlock"), Int(row, "nonZeros"), stages, bool.Parse(row["stagesValid"]),
            Number(row, "peakWorkingSetMb"), Number(row, "allocatedBytesPerModelSecond"), row["checksum"]);
    }

    private static int Int(Dictionary<string, string> row, string name) =>
        int.Parse(row[name], CultureInfo.InvariantCulture);

    private static double Number(Dictionary<string, string> row, string name) =>
        double.Parse(row[name], CultureInfo.InvariantCulture);

    private static string Line(RunSpec spec, int? repeat, RunResult? result, string? skipReason)
    {
        var stats = result?.Stats;
        var stages = result?.Stages;
        object?[] values =
        [
            spec.Series, spec.Network, spec.Size, spec.Dx, spec.Batches, spec.Threads, spec.Interval, spec.Seed,
            repeat, stats?.Nodes, stats?.Arcs, stats?.Pipes, stats?.Stations, stats?.Pumps, stats?.ClosedValves,
            stats?.Rings, stats?.PipeLengthKm, result?.Points, result?.SteadyMs, result?.SteadyIterations,
            result?.InitializeMs, result?.PublicStepMsPerModelSecond, result?.NsPerPointUpdate,
            result?.NewtonPerInnerStep, result?.LinearSolvesPerInnerStep, result?.BlockCount, result?.LargestBlock,
            result?.NonZeros, stages?.PrepareMs, stages?.HydraulicMs, stages?.CompleteMs, stages?.WriteMs,
            stages?.TransportMs, stages?.EvaluateMs, stages?.LinearizeMs, stages?.AssembleMs, stages?.LuMs,
            stages?.CorrectMs, stages?.StructureMs, stages?.SnapshotMs, result?.StagesValid,
            result?.PeakWorkingSetMb, result?.AllocatedBytesPerModelSecond, result?.Checksum, skipReason
        ];
        return string.Join(',', values.Select(Field));
    }

    private static string Field(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
