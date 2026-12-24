using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using HydroNet.Solvers.Transport;

namespace HydroNet.Solvers.Dynamic;

/// <summary>Расчётное состояние нестационарного решателя, построенное по графу с принятым профилем.</summary>
internal sealed class DynamicSetup
{
    private DynamicSetup(Graph graph, ComputationalNetwork network, WaveTwoPort[] waves, ITwoPortArc[] ports,
        WaveGrid[] grids, WavePreparationPlan preparation, Dictionary<long, IWaveBatchArc> batchWaves, double timeStep, int maxDegree)
    {
        Graph = graph;
        Network = network;
        Waves = waves;
        Ports = ports;
        Grids = grids;
        Preparation = preparation;
        BatchWaves = batchWaves;
        Transport = batchWaves.Count == 0 ? null : new WaveTransport(graph, batchWaves, maxDegree);
        Restorables = [.. ports.OfType<IRestorableArc>()];
        TimeDependents = [.. graph.Arcs.Select(arc => arc.Model).OfType<ITimeDependentArc>()];
        TimeStep = timeStep;
    }

    public Graph Graph { get; }
    public ComputationalNetwork Network { get; }
    public WaveTwoPort[] Waves { get; }
    public ITwoPortArc[] Ports { get; }
    public WaveGrid[] Grids { get; }
    public WavePreparationPlan Preparation { get; }
    public Dictionary<long, IWaveBatchArc> BatchWaves { get; }
    public WaveTransport? Transport { get; }
    public IRestorableArc[] Restorables { get; }

    /// <summary>Модели дуг, управление которых меняется во времени, в порядке добавления дуг.</summary>
    public ITimeDependentArc[] TimeDependents { get; }
    public double TimeStep { get; }

    /// <summary>
    /// Проверяет параметры, строит сетки волновых труб, согласует стационарный профиль и собирает расчётную сеть.
    /// </summary>
    /// <remarks>При исключении во время согласования профиля граф возвращается к исходному состоянию.</remarks>
    public static DynamicSetup Build(Graph graph, WaveOptions options, HydraulicSolver hydraulic,
        Func<double, double> chooseTimeStep)
    {
        ValidateOptions(graph, options);
        var survey = SurveyArcs(graph, options);
        var timeStep = ChooseTimeStep(survey, chooseTimeStep);
        var (grids, views, hasWaveProfile) = BuildGrids(graph, survey.Calculations, timeStep);
        RefineSteadyProfile(graph, views, survey.BatchWaves, hasWaveProfile, hydraulic, options.Hydraulic);
        var (network, waves, ports) = BuildNetwork(graph, survey.Calculations);

        var portArray = ports.ToArray();
        var gridArray = grids.ToArray();
        var preparation = WavePreparationPlan.Build(portArray, gridArray, options.MaxDegreeOfParallelism);

        // The network is complete and valid before any pipe description changes its profile source.
        foreach (var wave in waves)
            wave.Wave.Activate();
        return new DynamicSetup(graph, network, [.. waves], portArray, gridArray, preparation, survey.BatchWaves,
            timeStep, options.MaxDegreeOfParallelism);
    }

    private static void ValidateOptions(Graph graph, WaveOptions options)
    {
        Guard.IsTrue(double.IsFinite(options.WaveSpeedTolerance) && options.WaveSpeedTolerance >= 0, nameof(options));
        Guard.IsGreaterThanOrEqualTo(options.MaxDegreeOfParallelism, 0);
        Guard.IsNotNull(options.Hydraulic, nameof(options));
        HydraulicSolver.ValidateOptions(options.Hydraulic);
        Guard.IsGreaterThan(graph.Nodes.Count, 0, nameof(graph));

        Guard.IsNotNull(options.InitialBatches);
        if (!options.EnableBatchTracking && options.InitialBatches.Count != 0)
            throw new ArgumentException("Нельзя задать начальные партии при отключённом переносе.", nameof(options));
        Guard.IsNotNull(options.BatchTolerance);
        var tolerance = options.BatchTolerance;
        Guard.IsTrue(double.IsFinite(tolerance.Fraction) && tolerance.Fraction >= 0, nameof(options));
        Guard.IsTrue(double.IsFinite(tolerance.Temperature) && tolerance.Temperature >= 0, nameof(options));
    }

    private sealed record ArcSurvey(object[] Calculations, Dictionary<long, IWaveBatchArc> BatchWaves,
        double MaxWaveSpeed, double MaxFrozenSpeed, List<(double TimeStep, double WaveSpeed)> PreviousGrids);

    private static ArcSurvey SurveyArcs(Graph graph, WaveOptions options)
    {
        var tolerance = options.BatchTolerance;
        var batchWaves = new Dictionary<long, IWaveBatchArc>();
        var calculations = new object[graph.Arcs.Count];
        var maxWaveSpeed = 0.0;
        var maxFrozenSpeed = 0.0;
        var previousGrids = new List<(double TimeStep, double WaveSpeed)>();
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model ?? throw new ArgumentException($"У дуги {arc.Id} нет модели.", nameof(graph));
            var calculation = PipeCalculations.For(model, CalculationKind.Wave);
            if (calculation is IWaveArc { IsWave: true } wave)
            {
                if (model is IPipeArc { HasProfile: false } or ISegmentedArc { HasProfile: false })
                    throw new InvalidOperationException($"У волновой дуги {arc.Id} нет профиля.");
                if (options.EnableBatchTracking && wave is IWaveBatchArc batches)
                {
                    batchWaves.Add(arc.Id, batches);
                    var flow = model.InletFlow;
                    if (model is not IPipeArc { HasWaveProfile: true })
                    {
                        if (flow.MassFlowRate < 0)
                            flow = model.OutletFlow;
                        else if (flow.MassFlowRate == 0 && arc.Start.Model is { } start)
                            flow = start.CalcFlow;
                    }
                    var fallback = flow.Mixture is null ? null : new WaveFluid(flow.Mixture, flow.Temperature);
                    batches.ConfigureBatches(options.InitialBatches.GetValueOrDefault(arc.Id), fallback, tolerance);
                }
                var speed = wave.EstimateWaveSpeed();
                maxWaveSpeed = Math.Max(maxWaveSpeed, speed);
                var previous = (wave as IWaveBatchArc)?.PreviousGrid;
                if (previous is { } grid)
                    previousGrids.Add(grid);
                maxFrozenSpeed = Math.Max(maxFrozenSpeed, previous?.WaveSpeed ?? speed);
            }
            else if (calculation is ITwoPortArc and not IRestorableArc)
                throw new ArgumentException(
                    $"Двухполюсник дуги {arc.Id} не реализует IRestorableArc: шаг пользователя нельзя откатить.",
                    nameof(graph));
            calculations[i] = calculation;
        }
        foreach (var (id, fill) in options.InitialBatches)
        {
            Guard.IsNotNull(fill);
            if (!batchWaves.ContainsKey(id))
                throw new ArgumentException($"Нет волновой дуги с партиями {id}.", nameof(options));
        }
        return new ArcSurvey(calculations, batchWaves, maxWaveSpeed, maxFrozenSpeed, previousGrids);
    }

    private static double ChooseTimeStep(ArcSurvey survey, Func<double, double> chooseTimeStep)
    {
        var timeStep = survey.MaxWaveSpeed > 0 ? chooseTimeStep(survey.MaxWaveSpeed) : 1;
        var previousGrids = survey.PreviousGrids;
        if (previousGrids.Count > 0)
        {
            var frozenStep = chooseTimeStep(survey.MaxFrozenSpeed);
            if (previousGrids.All(grid => grid.TimeStep == frozenStep))
                timeStep = frozenStep;
            // The new step may coincide with a previous grid whose frozen speed is higher.
            else if (previousGrids.Any(grid => grid.TimeStep == timeStep && chooseTimeStep(grid.WaveSpeed) < timeStep))
                timeStep = frozenStep;
        }
        return timeStep;
    }

    private static (List<WaveGrid> Grids, Dictionary<long, ISegmentedArc> Views, bool HasWaveProfile) BuildGrids(
        Graph graph, object[] calculations, double timeStep)
    {
        var grids = new List<WaveGrid>();
        var views = new Dictionary<long, ISegmentedArc>();
        var hasWaveProfile = false;
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            if (calculations[i] is not IWaveArc { IsWave: true } wave)
                continue;
            hasWaveProfile |= graph.Arcs[i].Model is IPipeArc { HasWaveProfile: true };
            grids.Add(wave.Build(timeStep));
            views.Add(graph.Arcs[i].Id, wave.SteadyView);
        }
        return (grids, views, hasWaveProfile);
    }

    private static void RefineSteadyProfile(Graph graph, Dictionary<long, ISegmentedArc> views,
        Dictionary<long, IWaveBatchArc> batchWaves, bool hasWaveProfile, HydraulicSolver hydraulic,
        HydraulicOptions options)
    {
        // A later refinement may fail after a successful steady solve has already written graph flows.
        var snapshot = views.Count > 0 && !hasWaveProfile ? GraphSnapshot.Capture(graph) : null;
        try
        {
            for (var pass = 1; ; pass++)
            {
                if (snapshot is not null)
                {
                    var steady = ComputationalNetwork.BuildSteady(graph, views, batchWaves);
                    hydraulic.Solve(steady, options, CancellationToken.None, writeSteadyResults: true);
                }
                foreach (var wave in batchWaves.Values)
                    wave.FinishInitialization();
                var changed = batchWaves.FirstOrDefault(pair => pair.Value.RequiresSteadyRefresh);
                if (snapshot is null || changed.Value is null)
                    break;
                if (pass == 20)
                    throw new InvalidOperationException($"Не согласованы свойства сегментов дуги {changed.Key} за 20 проходов.");
            }
        }
        catch
        {
            snapshot?.Restore(graph);
            throw;
        }
    }

    private static (ComputationalNetwork Network, List<WaveTwoPort> Waves, List<ITwoPortArc> Ports) BuildNetwork(
        Graph graph, object[] calculations)
    {
        var network = ComputationalNetwork.Create(graph);
        var waves = new List<WaveTwoPort>();
        var ports = new List<ITwoPortArc>();
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model!;
            var start = network.GraphNodeIndex(arc.Start);
            var end = network.GraphNodeIndex(arc.End);
            var calculation = calculations[i];
            ITwoPortArc? port = null;
            if (calculation is IWaveArc { IsWave: true } wave)
            {
                var adapter = new WaveTwoPort(model, wave);
                waves.Add(adapter);
                port = adapter;
            }
            else if (calculation is ITwoPortArc element)
                port = element;

            if (port is not null)
            {
                network.AddBranch(new TwoPortBranch(start, end, arc.Id, port),
                    model.InletFlow.MassFlowRate, model.OutletFlow.MassFlowRate);
                ports.Add(port);
            }
            else if (calculation is ISegmentedArc pipe)
                network.AddSegments(arc.Id, model, pipe, start, end);
            else
                network.AddBranch(new ModelBranch(start, end, model));
        }
        return (network, waves, ports);
    }
}
