using System.Diagnostics;
using HydroNet.Abstractions.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using HydroNet.Solvers.Transport;

namespace HydroNet.Scaling.Measure;

/// <summary>
/// Повторяет успешную ветку <see cref="DynamicSolver.Step"/> с замером стадий: тот же порядок вызовов, допуски и
/// внутренний шаг, но без снимка состояния и отката.
/// </summary>
/// <remarks>Включает <see cref="HydraulicSolver.Diagnostics"/> переданного решателя. Один экземпляр — одна сеть.</remarks>
public sealed class StageDriver
{
    private const double MultipleTolerance = 1e-9;

    private readonly HydraulicSolver _hydraulic;
    private readonly ComputationalNetwork _network;
    private readonly WavePreparationPlan _preparation;
    private readonly ITwoPortArc[] _ports;
    private readonly WaveTransport? _transport;
    private readonly bool _hasWaves;
    private long _prepare, _solve, _complete, _write, _transportTicks;
    private HydraulicDiagnostics _start = new();

    /// <summary>Инициализирует расчёт так же, как <see cref="DynamicSolver.Initialize(Graph, WaveOptions, double)"/>.</summary>
    /// <param name="graph">Граф после стационарного расчёта.</param>
    /// <param name="options">Параметры волнового расчёта.</param>
    /// <param name="hydraulic">Узловой решатель МГГ.</param>
    public StageDriver(Graph graph, WaveOptions options, HydraulicSolver hydraulic)
    {
        ArgumentNullException.ThrowIfNull(options);
        _hydraulic = hydraulic;
        var setup = DynamicSetup.Build(graph, options, hydraulic,
            maxWaveSpeed => WaveTimeStep.Choose(maxWaveSpeed, options.MaxSegmentLength).TimeStep);
        _network = setup.Network;
        _preparation = setup.Preparation;
        _ports = setup.Ports;
        _transport = setup.Transport;
        _hasWaves = setup.Waves.Length > 0;
        TimeStep = setup.TimeStep;
        Points = setup.Grids.Sum(grid => grid.CharacteristicSegments + (grid.RemainderLength > 0 ? 2L : 1L));
        hydraulic.Diagnostics.Enabled = true;
        ResetTimes();
    }

    /// <summary>Внутренний шаг Δt, с.</summary>
    public double TimeStep { get; }

    /// <summary>Число расчётных точек волновых сеток.</summary>
    public long Points { get; }

    /// <summary>Длительности стадий, накопленные с создания или <see cref="ResetTimes"/>.</summary>
    public StageTimes Times
    {
        get
        {
            var d = _hydraulic.Diagnostics;
            return new StageTimes(Ms(_prepare), Ms(_solve), Ms(_complete), Ms(_write), Ms(_transportTicks),
                Ms(d.EvaluateTicks - _start.EvaluateTicks), Ms(d.LinearizeTicks - _start.LinearizeTicks),
                Ms(d.AssembleTicks - _start.AssembleTicks), Ms(d.LuTicks - _start.LuTicks),
                Ms(d.CorrectTicks - _start.CorrectTicks), Ms(d.StructureTicks - _start.StructureTicks));
        }
    }

    /// <summary>Обнуляет накопленные длительности (например, после разогрева).</summary>
    public void ResetTimes()
    {
        _prepare = _solve = _complete = _write = _transportTicks = 0;
        var d = _hydraulic.Diagnostics;
        _start = new HydraulicDiagnostics
        {
            EvaluateTicks = d.EvaluateTicks, LinearizeTicks = d.LinearizeTicks, AssembleTicks = d.AssembleTicks,
            LuTicks = d.LuTicks, CorrectTicks = d.CorrectTicks, StructureTicks = d.StructureTicks
        };
    }

    /// <summary>Продвигает состояние на шаг пользователя, как успешный <see cref="DynamicSolver.Step"/>.</summary>
    /// <param name="userStep">Шаг пользователя, с, кратный <see cref="TimeStep"/>.</param>
    /// <param name="options">Допуски МГГ.</param>
    public void Step(double userStep, HydraulicOptions options)
    {
        var (count, inner) = (1, userStep);
        if (_hasWaves)
        {
            var ratio = Math.Round(userStep / TimeStep);
            if (ratio < 1 || Math.Abs(userStep - ratio * TimeStep) > MultipleTolerance * userStep)
                throw new ArgumentOutOfRangeException(nameof(userStep), userStep, "Шаг не кратен внутреннему.");
            (count, inner) = ((int)ratio, TimeStep);
        }
        HydraulicSolver.ValidateOptions(options);
        var token = CancellationToken.None;

        var t0 = Stopwatch.GetTimestamp();
        _network.RefreshBoundaries();
        _network.RefreshClosures();
        var t1 = Stopwatch.GetTimestamp();
        _prepare += t1 - t0;
        _transport?.BeginUserStep();
        var t2 = Stopwatch.GetTimestamp();
        _transportTicks += t2 - t1;
        for (var i = 0; i < count; i++)
        {
            var a = Stopwatch.GetTimestamp();
            _transport?.Capture();
            var b = Stopwatch.GetTimestamp();
            _preparation.BeginStep(inner, token);
            var c = Stopwatch.GetTimestamp();
            _hydraulic.Solve(_network, options, token, dynamicStep: true);
            var d = Stopwatch.GetTimestamp();
            foreach (var port in _ports)
                port.CompleteStep();
            var e = Stopwatch.GetTimestamp();
            _network.WriteResults();
            var f = Stopwatch.GetTimestamp();
            _transport?.Complete(inner, options.FlowRateAccuracy, token);
            var g = Stopwatch.GetTimestamp();
            _transportTicks += b - a + (g - f);
            _prepare += c - b;
            _solve += d - c;
            _complete += e - d;
            _write += f - e;
        }
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
