using System.Diagnostics;
using System.Text.Json;

namespace HydroNet.Scaling.Measure;

/// <summary>Итог одной точки ряда.</summary>
/// <param name="Spec">Параметры точки.</param>
/// <param name="Median">Медианы по повторам; null, если точка пропущена.</param>
/// <param name="SkipReason">Причина пропуска; null, если точка измерена.</param>
public sealed record PointOutcome(RunSpec Spec, RunResult? Median, string? SkipReason)
{
    /// <summary>Коммит прогона, в котором получен итог; пусто, если неизвестен.</summary>
    public string Commit { get; init; } = "";
}

/// <summary>Выполняет точки рядов в дочерних процессах в пределах бюджетов времени и памяти.</summary>
/// <remarks>
/// Бюджет <c>perPoint</c> покрывает все повторы точки, <c>total</c> отсчитывается от первого вызова <see cref="Run"/>
/// и общий для всех вызовов, память дочернего процесса опрашивается раз в секунду. После пропуска точки по времени,
/// памяти или ошибке остальные точки той же сети того же ряда в этом вызове не запускаются; в ряду
/// <see cref="ThreadsSeries"/> точки различаются не размером, поэтому запускаются все.
/// </remarks>
public sealed class SeriesRunner
{
    /// <summary>Имя ряда по числу потоков: в нём измеряется только публичный шаг.</summary>
    public const string ThreadsSeries = "threads";

    private const string Timeout = "timeout";
    private const string OutOfMemory = "memory";
    private const string LargerFailed = "skipped after larger point failed";
    private const string BudgetExhausted = "budget exhausted";

    private readonly TimeSpan _perPoint;
    private readonly TimeSpan _total;
    private readonly long _memoryBytes;
    private readonly Func<RunSpec, int, Process> _start;
    private readonly Stopwatch _elapsed = new();
    private readonly List<(int Repeat, RunResult Result)> _raw = [];

    /// <summary>Создаёт исполнитель рядов.</summary>
    /// <param name="perPoint">Бюджет одной точки на все повторы.</param>
    /// <param name="total">Общий бюджет.</param>
    /// <param name="memoryBytes">Наибольший рабочий набор дочернего процесса, байт.</param>
    /// <param name="start">
    /// Запускает дочерний процесс повтора с перенаправленными stdout (последняя строка — <see cref="RunResult"/> в
    /// JSON) и stderr (первая строка — сообщение об ошибке при ненулевом коде выхода).
    /// </param>
    public SeriesRunner(TimeSpan perPoint, TimeSpan total, long memoryBytes, Func<RunSpec, int, Process> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _perPoint = perPoint;
        _total = total;
        _memoryBytes = memoryBytes;
        _start = start;
    }

    /// <summary>Вызывается после каждой точки, измеренной или пропущенной.</summary>
    public Action<PointOutcome>? PointCompleted { get; init; }

    /// <summary>Результаты всех выполненных повторов с номером повтора, включая повторы пропущенных точек.</summary>
    public IReadOnlyList<(int Repeat, RunResult Result)> Raw => _raw;

    /// <summary>Выполняет точки по порядку; точки одной сети ряда должны идти по возрастанию размера.</summary>
    /// <param name="specs">Точки.</param>
    /// <param name="repeats">Число повторов точки, каждый в отдельном процессе.</param>
    /// <returns>Итоги в порядке <paramref name="specs"/>.</returns>
    public IReadOnlyList<PointOutcome> Run(IEnumerable<RunSpec> specs, int repeats)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentOutOfRangeException.ThrowIfLessThan(repeats, 1);
        _elapsed.Start();
        var failed = new HashSet<(string Series, string Network)>();
        var outcomes = new List<PointOutcome>();
        foreach (var spec in specs)
        {
            var outcome = RunPoint(spec, repeats, failed);
            outcomes.Add(outcome);
            PointCompleted?.Invoke(outcome);
        }
        return outcomes;
    }

    private PointOutcome RunPoint(RunSpec spec, int repeats,
        HashSet<(string Series, string Network)> failed)
    {
        if (_elapsed.Elapsed >= _total)
            return Skip(spec, BudgetExhausted);
        if (failed.Contains((spec.Series, spec.Network)))
            return Skip(spec, LargerFailed);

        var point = Stopwatch.StartNew();
        var results = new List<RunResult>();
        for (var repeat = 0; repeat < repeats; repeat++)
        {
            var (result, reason) = RunRepeat(spec, repeat, point);
            if (result is null)
            {
                // Points of the threads series differ by thread count, not size: a failure says nothing about others.
                if (reason != BudgetExhausted && spec.Series != ThreadsSeries)
                    failed.Add((spec.Series, spec.Network));
                return Skip(spec, reason!);
            }
            results.Add(result);
            _raw.Add((repeat, result));
        }
        return new PointOutcome(spec, Median(results), null);
    }

    private static PointOutcome Skip(RunSpec spec, string reason) => new(spec, null, reason);

    private (RunResult? Result, string? Reason) RunRepeat(RunSpec spec, int repeat, Stopwatch point)
    {
        if (_elapsed.Elapsed >= _total)
            return (null, BudgetExhausted);
        if (point.Elapsed >= _perPoint)
            return (null, Timeout);

        using var process = _start(spec, repeat);
        // Both pipes are drained while waiting, otherwise a talkative child blocks.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        while (true)
        {
            var left = Math.Min((_perPoint - point.Elapsed).TotalMilliseconds,
                (_total - _elapsed.Elapsed).TotalMilliseconds);
            if (process.WaitForExit((int)Math.Clamp(left, 0, 1000)))
                break;

            var reason = _elapsed.Elapsed >= _total ? BudgetExhausted
                : point.Elapsed >= _perPoint ? Timeout
                : WorkingSet(process) > _memoryBytes ? OutOfMemory
                : null;
            if (reason is null)
                continue;

            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return (null, reason);
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            var message = FirstLine(error.GetAwaiter().GetResult()) ?? $"exit code {process.ExitCode}";
            return (null, $"error: {message}");
        }

        var json = output.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        try
        {
            return json is null
                ? (null, "error: child printed no result")
                : (JsonSerializer.Deserialize<RunResult>(json), null);
        }
        catch (JsonException exception)
        {
            return (null, $"error: {FirstLine(exception.Message)}");
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    // PeakWorkingSet64 is zero on macOS, hence the current resident size as well.
    private static long WorkingSet(Process process)
    {
        process.Refresh();
        try
        {
            return Math.Max(process.PeakWorkingSet64, process.WorkingSet64);
        }
        catch (InvalidOperationException)
        {
            return 0; // The child exited between the wait and the query.
        }
    }

    private static RunResult Median(List<RunResult> results)
    {
        double Of(Func<RunResult, double> value)
        {
            var sorted = results.Select(value).Order().ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }

        var first = results[0];
        var stages = results.Any(result => result.Stages is null)
            ? null
            : new StageTimes(Of(r => r.Stages!.PrepareMs), Of(r => r.Stages!.HydraulicMs),
                Of(r => r.Stages!.CompleteMs), Of(r => r.Stages!.WriteMs), Of(r => r.Stages!.TransportMs),
                Of(r => r.Stages!.EvaluateMs), Of(r => r.Stages!.LinearizeMs), Of(r => r.Stages!.AssembleMs),
                Of(r => r.Stages!.LuMs), Of(r => r.Stages!.CorrectMs), Of(r => r.Stages!.StructureMs),
                Of(r => r.Stages!.SnapshotMs));
        return first with
        {
            SteadyMs = Of(r => r.SteadyMs),
            InitializeMs = Of(r => r.InitializeMs),
            PublicStepMsPerModelSecond = Of(r => r.PublicStepMsPerModelSecond),
            NsPerPointUpdate = Of(r => r.NsPerPointUpdate),
            Stages = stages,
            // Stages are published only if every repeat agreed with the public step and reproduced the fields.
            StagesValid = results.All(r => r.StagesValid && r.Checksum == first.Checksum),
            PeakWorkingSetMb = Of(r => r.PeakWorkingSetMb),
            AllocatedBytesPerModelSecond = Of(r => r.AllocatedBytesPerModelSecond)
        };
    }
}
