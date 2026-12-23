using System.Diagnostics;
using HydroNet.Fluids.Oil;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Scaling.Measure;

/// <summary>Измеряет одну точку ряда (один повтор) в текущем процессе.</summary>
public static class PointRunner
{
    /// <summary>Разогрев перед измеряемым интервалом, с модельного времени.</summary>
    private const int WarmUpSeconds = 10;

    private const double UserStep = 1;
    private const double StageTolerance = 0.05;

    private static bool _jitWarm;

    private sealed record PublicRun(NetworkStats Stats, long Points, double SteadyMs, int SteadyIterations,
        double InitializeMs, double StepMs, double InnerSteps, long Iterations, long LinearSolves, int BlockCount,
        int LargestBlock, int NonZeros, double PeakWorkingSetMb, double AllocatedBytes, string Checksum);

    /// <summary>Строит сеть точки по параметрам ряда.</summary>
    /// <param name="spec">Параметры точки.</param>
    /// <returns>Сеть до стационарного расчёта.</returns>
    /// <exception cref="ArgumentException">Неизвестное имя сети.</exception>
    public static BuiltNetwork Build(RunSpec spec)
    {
        IReadOnlyList<Oil> oils = spec.Batches ? Scenario.BatchOils : [Scenario.HydraulicOil];
        return spec.Network switch
        {
            "druzhba" => Druzhba.Build(spec.Size, spec.Dx, oils),
            "synthetic" => Synthetic.Build(spec.Size, spec.Seed, spec.Dx, oils),
            _ => throw new ArgumentException($"Неизвестная сеть '{spec.Network}'.", nameof(spec))
        };
    }

    /// <summary>Число расчётных точек волновых сеток сети точки.</summary>
    /// <param name="spec">Параметры точки.</param>
    /// <returns>Число точек.</returns>
    /// <remarks>Строит сеть, решает стационар и инициализирует нестационарный решатель.</remarks>
    public static long CountPoints(RunSpec spec)
    {
        var network = Build(spec);
        Scenario.SolveSteady(network);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(network.Graph, Scenario.WaveOptions(network, spec.Dx, spec.Batches, spec.Threads));
        return Points(solver);
    }

    /// <summary>
    /// Строит сеть, решает стационар, инициализирует расчёт, разогревает его 10 с модельного времени и измеряет
    /// публичный <see cref="DynamicSolver.Step"/>; затем на втором экземпляре сети повторяет тот же интервал
    /// драйвером стадий (кроме ряда threads).
    /// </summary>
    /// <param name="spec">Параметры точки.</param>
    /// <returns>Результат повтора; длительности стадий — суммы за весь интервал.</returns>
    /// <remarks>
    /// Пиковый рабочий набор снимается до создания второго экземпляра. Счётчики МГГ берутся у драйвера стадий, чтобы
    /// диагностика не замедляла публичный шаг.
    /// </remarks>
    public static RunResult Run(RunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        WarmJit();
        var stagesMeasured = spec.Series != SeriesRunner.ThreadsSeries;
        var steps = (int)Math.Round(spec.Interval / UserStep);
        var run = RunPublic(spec, steps, countIterations: !stagesMeasured);

        var iterations = run.Iterations;
        var linearSolves = run.LinearSolves;
        StageTimes? stages = null;
        var valid = false;
        string? stageChecksum = null;
        if (stagesMeasured)
        {
            var network = Build(spec);
            Scenario.SolveSteady(network);
            var hydraulic = new HydraulicSolver();
            var driver = new StageDriver(network.Graph,
                Scenario.WaveOptions(network, spec.Dx, spec.Batches, spec.Threads), hydraulic);
            for (var step = 0; step < WarmUpSeconds; step++)
            {
                Scenario.Apply(network, step);
                driver.Step(UserStep, Scenario.HydraulicOptions);
            }

            // Diagnostics first: ResetTimes takes its baseline from them.
            hydraulic.Diagnostics.Reset();
            driver.ResetTimes();
            GC.Collect();
            for (var step = 0; step < steps; step++)
            {
                Scenario.Apply(network, WarmUpSeconds + step);
                driver.Step(UserStep, Scenario.HydraulicOptions);
            }

            stages = driver.Times;
            iterations = hydraulic.Diagnostics.Iterations;
            linearSolves = hydraulic.Diagnostics.LinearSolves;
            var sum = stages.PrepareMs + stages.HydraulicMs + stages.CompleteMs + stages.WriteMs +
                      stages.TransportMs + stages.SnapshotMs;
            stageChecksum = FieldChecksum.Of(network.Graph);
            valid = stageChecksum == run.Checksum &&
                    Math.Abs(sum / run.StepMs - 1) <= StageTolerance;
        }

        return new RunResult(spec, run.Stats, run.Points, run.SteadyMs, run.SteadyIterations, run.InitializeMs,
            run.StepMs / spec.Interval, run.StepMs * 1e6 / (run.Points * run.InnerSteps),
            iterations / run.InnerSteps, linearSolves / run.InnerSteps, run.BlockCount, run.LargestBlock,
            run.NonZeros, stages, valid, run.PeakWorkingSetMb, run.AllocatedBytes / spec.Interval, run.Checksum)
        {
            StageChecksum = stageChecksum
        };
    }

    // A separate method, so that the measured instance is collectable while the stage driver runs.
    private static PublicRun RunPublic(RunSpec spec, int steps, bool countIterations)
    {
        using var memory = new PeakMemory();
        var network = Build(spec);
        var steady = new HydraulicSolver();
        steady.Diagnostics.Enabled = true;
        var start = Stopwatch.GetTimestamp();
        Scenario.SolveSteady(network, steady);
        var steadyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        var options = Scenario.WaveOptions(network, spec.Dx, spec.Batches, spec.Threads);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        start = Stopwatch.GetTimestamp();
        solver.Initialize(network.Graph, options);
        var initializeMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        for (var step = 0; step < WarmUpSeconds; step++)
        {
            Scenario.Apply(network, step);
            solver.Step(UserStep, Scenario.HydraulicOptions);
        }

        hydraulic.Diagnostics.Enabled = countIterations;
        hydraulic.Diagnostics.Reset();
        GC.Collect();
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var ticks = 0L;
        for (var step = 0; step < steps; step++)
        {
            Scenario.Apply(network, WarmUpSeconds + step);
            start = Stopwatch.GetTimestamp();
            solver.Step(UserStep, Scenario.HydraulicOptions);
            ticks += Stopwatch.GetTimestamp() - start;
        }
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;

        var diagnostics = hydraulic.Diagnostics;
        return new PublicRun(network.Stats, Points(solver), steadyMs, (int)steady.Diagnostics.Iterations,
            initializeMs, ticks * 1000.0 / Stopwatch.Frequency, steps * Math.Round(UserStep / solver.TimeStep),
            diagnostics.Iterations, diagnostics.LinearSolves, diagnostics.BlockCount, diagnostics.LargestBlock,
            diagnostics.NonZeros, memory.PeakMb(), allocated, FieldChecksum.Of(network.Graph));
    }

    private static long Points(DynamicSolver solver) =>
        solver.Grids.Sum(grid => grid.CharacteristicSegments + (grid.RemainderLength > 0 ? 2L : 1L));

    // Without it the steady and initialization times of small networks are mostly JIT compilation, which would
    // flatten their slopes.
    private static void WarmJit()
    {
        if (_jitWarm)
            return;
        var network = Druzhba.Build(1, 5000, [Scenario.HydraulicOil]);
        Scenario.SolveSteady(network);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(network.Graph, Scenario.WaveOptions(network, 5000, batches: false, threads: 1));
        solver.Step(UserStep, Scenario.HydraulicOptions);
        _jitWarm = true;
    }

    // Process.PeakWorkingSet64 is always zero on macOS, so the resident size is sampled.
    private sealed class PeakMemory : IDisposable
    {
        private readonly Timer _timer;
        private long _peak;

        public PeakMemory() => _timer = new Timer(_ => Sample(), null, 0, 100);

        public double PeakMb()
        {
            Sample();
            return Interlocked.Read(ref _peak) / (1024.0 * 1024.0);
        }

        public void Dispose() => _timer.Dispose();

        private void Sample()
        {
            var current = Environment.WorkingSet;
            long seen;
            while (current > (seen = Interlocked.Read(ref _peak)) &&
                   Interlocked.CompareExchange(ref _peak, current, seen) != seen)
            {
            }
        }
    }
}
