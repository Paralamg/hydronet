using System.Globalization;
using System.Text;
using HydroNet.Scaling.Measure;

namespace HydroNet.Scaling.Report;

/// <summary>Среда прогона.</summary>
/// <param name="Commit">Коммит репозитория, на котором записан отчёт; коммит каждой точки — в таблицах.</param>
/// <param name="Cpu">Процессор.</param>
/// <param name="Os">Операционная система.</param>
/// <param name="Dotnet">Версия .NET.</param>
/// <param name="LogicalCores">Число логических ядер.</param>
public sealed record EnvironmentInfo(string Commit, string Cpu, string Os, string Dotnet, int LogicalCores);

/// <summary>Пишет отчёт <c>report.md</c>: среда, таблицы рядов, наклоны и вывод по критерию.</summary>
/// <remarks><c>raw.csv</c> и <c>summary.csv</c> пишет <see cref="Csv"/>.</remarks>
public static class ReportWriter
{
    private const double StepLimit = 1.1;
    private const double SteadyLimit = 1.2;
    private const double GridGrowthLimit = 20;
    private const string TooFew = "недостаточно точек";
    private const string None = "—";

    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };

    // The stages from Evaluate to Structure are parts of Hydraulic.
    private static readonly (string Name, Func<StageTimes, double> Ms)[] Stages =
    [
        ("Prepare", s => s.PrepareMs), ("Hydraulic", s => s.HydraulicMs), ("Complete", s => s.CompleteMs),
        ("Write", s => s.WriteMs), ("Transport", s => s.TransportMs), ("Snapshot", s => s.SnapshotMs),
        ("Evaluate", s => s.EvaluateMs), ("Linearize", s => s.LinearizeMs), ("Assemble", s => s.AssembleMs),
        ("Lu", s => s.LuMs), ("Correct", s => s.CorrectMs), ("Structure", s => s.StructureMs)
    ];

    /// <summary>Перезаписывает <c>report.md</c>.</summary>
    /// <param name="directory">Каталог результатов; создаётся при необходимости.</param>
    /// <param name="outcomes">Итоги точек.</param>
    /// <param name="env">Среда прогона.</param>
    public static void Write(string directory, IReadOnlyList<PointOutcome> outcomes, EnvironmentInfo env)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(env);

        var verdicts = new StringBuilder();
        var sections = new StringBuilder();
        foreach (var series in SeriesPlan.All)
        {
            // Sizes of different networks are not comparable, so each network has its own tables and fits.
            var networks = outcomes.Where(o => o.Spec.Series == series).GroupBy(o => o.Spec.Network).ToList();
            foreach (var network in networks)
            {
                var several = networks.Count > 1;
                var label = $"`{series}`" + (several ? $", сеть {network.Key}" : "");
                var points = network.Where(o => o.Median is not null)
                    .Select(o => o.Median!)
                    .OrderBy(r => r.Spec.Size).ThenByDescending(r => r.Spec.Dx).ThenBy(r => r.Spec.Threads)
                    .ToList();

                sections.AppendLine($"## Ряд {series}" + (several ? $", сеть {network.Key}" : "")).AppendLine();
                if (points.Count == 0)
                {
                    sections.AppendLine("Измеренных точек нет.").AppendLine();
                    verdicts.AppendLine($"- {label}: измеренных точек нет.");
                    continue;
                }

                Measurements(sections, points);
                verdicts.AppendLine($"- {label}: " + series switch
                {
                    "grid" => Grid(sections, points),
                    SeriesRunner.ThreadsSeries => Threads(sections, points),
                    _ => SizeSlopes(sections, points)
                });
            }
        }

        var report = new StringBuilder();
        report.AppendLine("# Масштабирование HydroNet").AppendLine()
            .AppendLine("## Вывод").AppendLine()
            .Append(verdicts).AppendLine();
        Environment(report, env);
        report.Append(sections);
        Skipped(report, outcomes);

        Directory.CreateDirectory(directory);
        Csv.WriteAtomic(Path.Combine(directory, "report.md"), report.ToString());
    }

    private static void Environment(StringBuilder report, EnvironmentInfo env) => report
        .AppendLine("## Среда и метод").AppendLine()
        .AppendLine($"- Коммит отчёта: {env.Commit}; коммит, на котором измерена каждая точка, — в столбце " +
                    "«Коммит» таблиц")
        .AppendLine($"- CPU: {env.Cpu}")
        .AppendLine($"- ОС: {env.Os}")
        .AppendLine($"- .NET: {env.Dotnet}")
        .AppendLine($"- Логических ядер: {env.LogicalCores}")
        .AppendLine("- `TieredCompilation=false`, поэтому без dynamic PGO: иначе публичный `Step`, измеряемый " +
                    "первым, выполняется кодом tier-0.")
        .AppendLine("- Каждый повтор — отдельный процесс, в таблицах медианы повторов.")
        .AppendLine("- Стадии — суммы за измеряемый интервал, делённые на модельные секунды.")
        .AppendLine("- Память — пик `WorkingSet64`; на macOS сжатые страницы не учитываются.")
        .AppendLine("- `MaxDegreeOfParallelism = 1` во всех рядах, кроме `threads`.")
        .AppendLine("- Ряды, не запускавшиеся в последнем прогоне, сохранены из прежних прогонов в тот же " +
                    "каталог и могли измеряться в другой среде и на другом коммите.")
        .AppendLine();

    private static void Measurements(StringBuilder text, List<RunResult> points)
    {
        text.AppendLine("| Сеть | Размер | Δx, м | Потоки | Узлы + трубы | Точки | мс на модельную секунду | " +
                        "Стационар, мс | нс на точку | Итерации МГГ на шаг | Блоки | Наибольший блок | " +
                        "Пик памяти, МБ | Коммит |")
            .AppendLine("|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|---|");
        foreach (var r in points)
            text.AppendLine($"| {r.Spec.Network} | {r.Spec.Size} | {r.Spec.Dx.ToString(Numbers)} | " +
                            $"{r.Spec.Threads} | {GraphSize(r)} | {r.Points} | " +
                            $"{Format(r.PublicStepMsPerModelSecond, "F3")} | {Format(r.SteadyMs, "F0")} | " +
                            $"{Format(r.NsPerPointUpdate, "F1")} | {Format(r.NewtonPerInnerStep, "F2")} | " +
                            $"{r.BlockCount} | {r.LargestBlock} | {Format(r.PeakWorkingSetMb, "F0")} | " +
                            $"{CommitText(r.Commit)} |");
        text.AppendLine();
    }

    private static string SizeSlopes(StringBuilder text, List<RunResult> points)
    {
        var staged = points.Where(r => r.Stages is not null && r.StagesValid).ToList();
        var largest = staged.LastOrDefault();
        var superlinear = new List<string>();

        text.AppendLine("Наклоны b в log(время) = a + b·log(размер). Размер шага — точки сетки, стационара — " +
                        "узлы + трубы. Доля — от времени шага на наибольшем размере; стадии Evaluate–Structure " +
                        "входят в Hydraulic.").AppendLine()
            .AppendLine("| Величина | b | Порог | Доля |")
            .AppendLine("|---|--:|---|--:|");

        var total = Row("Итого на модельную секунду",
            points.Select(r => ((double)r.Points, r.PublicStepMsPerModelSecond)), StepLimit, None);
        var steady = Row("Стационар", points.Select(r => ((double)GraphSize(r), r.SteadyMs)), SteadyLimit, None);
        foreach (var (name, ms) in Stages)
        {
            var share = largest is null
                ? None
                : Format(100 * ms(largest.Stages!) / largest.Spec.Interval / largest.PublicStepMsPerModelSecond, "F1") +
                  " %";
            var slope = Row(name, staged.Select(r => ((double)r.Points, ms(r.Stages!) / r.Spec.Interval)),
                StepLimit, share);
            if (slope > StepLimit)
                superlinear.Add($"{name} (b = {Format(slope.Value, "F2")}, доля {share})");
        }
        text.AppendLine();

        var invalid = points.Count - staged.Count;
        if (invalid > 0)
            text.AppendLine($"Стадии недействительны или не измерялись для точек: {invalid}; в наклоны стадий они " +
                            "не входят.").AppendLine();

        return $"итого {Verdict(total, StepLimit)}, стационар {Verdict(steady, SteadyLimit)}, стадии с b > 1,1: " +
               (superlinear.Count > 0 ? string.Join(", ", superlinear)
                   : staged.Count < 3 ? TooFew : "нет") + ".";

        double? Row(string name, IEnumerable<(double, double)> values, double limit, string share)
        {
            var data = values.ToList();
            var slope = Slopes.Fit(data);
            var value = slope is { } b ? Format(b, "F2")
                : data.Count < 3 ? TooFew
                : "не определён";
            text.AppendLine($"| {name} | {value} | {Mark(slope, limit)} | {share} |");
            return slope;
        }
    }

    private static string Grid(StringBuilder text, List<RunResult> points)
    {
        if (points.Count < 2)
        {
            text.AppendLine($"Рост нс на точку: {TooFew}.").AppendLine();
            return $"{TooFew}.";
        }

        // Points are ordered from the coarsest grid to the finest.
        var (coarse, fine) = (points[0], points[^1]);
        var growth = 100 * (fine.NsPerPointUpdate / coarse.NsPerPointUpdate - 1);
        var result = $"рост нс на точку от Δx = {coarse.Spec.Dx.ToString(Numbers)} м до " +
                     $"Δx = {fine.Spec.Dx.ToString(Numbers)} м: {Format(growth, "F1")} % " +
                     $"({(growth > GridGrowthLimit ? ">" : "≤")} 20 %).";
        text.AppendLine(char.ToUpper(result[0]) + result[1..]).AppendLine();
        return result;
    }

    private static string Threads(StringBuilder text, List<RunResult> points)
    {
        var single = points.FirstOrDefault(r => r.Spec.Threads == 1);
        text.AppendLine("| Потоки | Ускорение | Суммы совпадают с 1 потоком |").AppendLine("|--:|--:|---|");
        foreach (var r in points)
        {
            var speedup = single is null
                ? None
                : Format(single.PublicStepMsPerModelSecond / r.PublicStepMsPerModelSecond, "F2");
            var same = single is null ? None : r.Checksum == single.Checksum ? "да" : "нет";
            text.AppendLine($"| {r.Spec.Threads} | {speedup} | {same} |");
        }
        text.AppendLine();

        return single is null ? "нет точки с 1 потоком, сравнивать не с чем."
            : points.Count < 2 ? $"{TooFew}."
            : points.All(r => r.Checksum == single.Checksum) ? "контрольные суммы совпадают с 1 потоком."
            : "контрольные суммы НЕ совпадают с 1 потоком.";
    }

    private static void Skipped(StringBuilder report, IReadOnlyList<PointOutcome> outcomes)
    {
        report.AppendLine("## Пропущенные точки").AppendLine();
        var skipped = outcomes.Where(o => o.Median is null).ToList();
        if (skipped.Count == 0)
        {
            report.AppendLine("Нет.");
            return;
        }

        report.AppendLine("| Ряд | Сеть | Размер | Δx, м | Потоки | Причина | Коммит |")
            .AppendLine("|---|---|--:|--:|--:|---|---|");
        foreach (var outcome in skipped)
        {
            var spec = outcome.Spec;
            report.AppendLine($"| {spec.Series} | {spec.Network} | {spec.Size} | {spec.Dx.ToString(Numbers)} | " +
                              $"{spec.Threads} | {outcome.SkipReason?.Replace("|", "\\|")} | " +
                              $"{CommitText(outcome.Commit)} |");
        }
    }

    private static string CommitText(string commit) => commit.Length == 0 ? "?" : commit;

    private static int GraphSize(RunResult result) => result.Stats.Nodes + result.Stats.Pipes;

    private static string Format(double value, string format) => value.ToString(format, Numbers);

    private static string Mark(double? slope, double limit) =>
        slope is { } b ? $"{(b > limit ? ">" : "≤")} {limit.ToString(Numbers)}" : None;

    private static string Verdict(double? slope, double limit) =>
        slope is { } b ? $"b = {Format(b, "F2")} ({Mark(slope, limit)})" : TooFew;
}
