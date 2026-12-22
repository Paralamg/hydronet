namespace HydroNet.Scaling.Measure;

/// <summary>Составляет точки рядов; ошибка построения сети при подсчёте точек не прерывает прогон.</summary>
internal static class SeriesPlan
{
    private const int Seed = 1;
    private const double Dx = 500;
    private const long MaxSyntheticPoints = 2_000_000;
    private const string NoSynthetic = "no synthetic point measured";

    /// <summary>Ряды в порядке выполнения, от дешёвых к дорогим.</summary>
    public static string[] All { get; } = ["druzhba", "synthetic", "grid", "batches", SeriesRunner.ThreadsSeries];

    /// <summary>Точки ряда.</summary>
    /// <param name="series">Имя ряда из <see cref="All"/>.</param>
    /// <param name="maxSize">Наибольшее число точек сетки; null — без ограничения.</param>
    /// <param name="measured">Итоги рядов, уже выполненных в этом прогоне.</param>
    /// <param name="countPoints">Число точек сетки сети точки; вызывается в текущем процессе вне бюджетов.</param>
    /// <returns>Точки для запуска и пропущенные без запуска.</returns>
    public static (List<RunSpec> Specs, List<PointOutcome> Failed) Create(string series, long? maxSize,
        IReadOnlyList<PointOutcome> measured, Func<RunSpec, long> countPoints)
    {
        var failed = new List<PointOutcome>();
        var specs = series switch
        {
            "druzhba" => Druzhba(batches: false, interval: 120),
            "grid" => Limit(new double[] { 1000, 500, 250, 125 }
                .Select(dx => new RunSpec(series, "druzhba", 4, dx, false, 1, 60, Seed))),
            "synthetic" => Synthetic(batches: false, interval: 120),
            // The same sizes of both networks, the cheap ones first.
            "batches" => [.. Druzhba(batches: true, interval: 600), .. Synthetic(batches: true, interval: 600)],
            _ => Threads()
        };
        return (specs, failed);

        List<RunSpec> Limit(IEnumerable<RunSpec> all) =>
            maxSize is not { } limit ? all.ToList() : all.Where(spec => Count(spec) <= limit).ToList();

        // A network that cannot be counted is recorded as skipped and never fits any limit.
        long Count(RunSpec spec)
        {
            try
            {
                return countPoints(spec);
            }
            catch (Exception exception)
            {
                var message = exception.Message.Split('\n', StringSplitOptions.TrimEntries)[0];
                failed.Add(new PointOutcome(spec, null, $"error: {message}"));
                return long.MaxValue;
            }
        }

        List<RunSpec> Druzhba(bool batches, double interval) => Limit(Enumerable.Range(1, 4)
            .Select(level => new RunSpec(series, "druzhba", level, Dx, batches, 1, interval, Seed)));

        List<RunSpec> Synthetic(bool batches, double interval) => Scales(new RunSpec(series, "synthetic", 1, Dx,
                batches, 1, interval, Seed))
            .Select(s => new RunSpec(series, "synthetic", s, Dx, batches, 1, interval, Seed)).ToList();

        // s = 1, 2, 4, ... while the network has at most maxSize points; the point count is linear in s.
        List<int> Scales(RunSpec unit)
        {
            var points = Count(unit);
            var scales = new List<int>();
            for (var s = 1; points != long.MaxValue && s * points <= (maxSize ?? MaxSyntheticPoints); s *= 2)
                scales.Add(s);
            return scales;
        }

        // The largest measured synthetic network; run on its own, the series takes the largest one within the limit.
        List<RunSpec> Threads()
        {
            RunSpec Spec(int size, int threads) => new(series, "synthetic", size, Dx, false, threads, 60, Seed);
            int[] threadCounts = [1, 4, 6];
            var synthetic = measured.Where(o => o.Spec.Series == "synthetic").ToList();
            if (synthetic.Count > 0 && synthetic.All(o => o.Median is null))
            {
                failed.AddRange(threadCounts.Select(t => new PointOutcome(Spec(1, t), null, NoSynthetic)));
                return [];
            }

            var size = synthetic.Count > 0
                ? synthetic.Where(o => o.Median is not null).Max(o => o.Spec.Size)
                : Scales(Spec(1, 1)).DefaultIfEmpty(0).Max();
            return size == 0 ? [] : threadCounts.Select(t => Spec(size, t)).ToList();
        }
    }
}
