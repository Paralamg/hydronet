using System.Globalization;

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
