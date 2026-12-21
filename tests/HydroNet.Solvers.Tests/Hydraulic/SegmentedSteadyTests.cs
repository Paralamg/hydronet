using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class SegmentedSteadyTests
{
    private const double Pin = 1e6, Nu = 1e-4, D = 0.1, Density = 850, Gravity = 9.81;
    private static readonly OilPassport Oil = new(1, 1, Density, Pin, null,
        new ViscosityData.Constant(Nu), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Oil]);
    private static readonly OilMixture Mix = new([(Oil, 1)]);

    /// <summary>Laminar pressure drop per metre for an incompressible oil, Pa·s/(kg·m).</summary>
    private static double LaminarSlope => 128 * Nu / (Math.PI * Math.Pow(D, 4));

    [TestCase(1)]
    [TestCase(10)]
    public void UniformPipeMatchesSingleSegment(int segments)
    {
        const double length = 100, g = 1;
        var outlet = ConsumerModel.FromMassFlowRate(2, g);
        var (graph, pipe) = Connect(outlet, Horizontal(length, length / segments));
        var (reference, _) = Connect(ConsumerModel.FromMassFlowRate(2, g), Horizontal(length, length));

        new HydraulicSolver().Solve(graph);
        new HydraulicSolver().Solve(reference);

        Assert.That(pipe.SegmentCount, Is.EqualTo(segments));
        var expected = Pin - LaminarSlope * length * g;
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expected).Within(1e-3));
        Assert.That(outlet.CalcFlow.Pressure,
            Is.EqualTo(reference.Nodes[1].Model!.CalcFlow.Pressure).Within(1e-6));
        Assert.That(pipe.HasProfile, Is.True);
        for (var i = 0; i <= segments; i++)
            Assert.That(pipe.Pressures[i], Is.EqualTo(Pin - LaminarSlope * pipe.Coordinates[i] * g).Within(1e-3));
        for (var k = 0; k < segments; k++)
            Assert.That(pipe.Steady().GetSegmentMassFlowRate(k), Is.EqualTo(g).Within(1e-8));
        Assert.That(pipe.InletFlow.Pressure, Is.EqualTo(Pin));
        Assert.That(pipe.OutletFlow.Pressure, Is.EqualTo(outlet.CalcFlow.Pressure));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(pipe.InletFlow.MassFlowRate));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(pipe.Steady().GetSegmentMassFlowRate(0)));
        Assert.That(new HydraulicSolver().CheckResiduals(graph, new()), Is.True);
    }

    [Test]
    public void InclinedPipeAtRest()
    {
        var outlet = ConsumerModel.FromMassFlowRate(2, 0);
        var geometry = new PipeGeometry(1000, D, 0, 100, [new ElevationPoint(0, 0), new ElevationPoint(1000, 50)]);
        var (graph, pipe) = Connect(outlet, geometry);

        new HydraulicSolver().Solve(graph);

        Assert.That(pipe.SegmentCount, Is.EqualTo(10));
        for (var i = 0; i <= pipe.SegmentCount; i++)
            Assert.That(pipe.Pressures[i], Is.EqualTo(Pin - Density * Gravity * pipe.Heights[i]).Within(1e-3));
        for (var k = 0; k < pipe.SegmentCount; k++)
            Assert.That(pipe.Steady().GetSegmentMassFlowRate(k), Is.Zero.Within(1e-8));
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(Pin - Density * Gravity * 50).Within(1e-3));
    }

    [Test]
    public void UnevenProfileSumsSegments()
    {
        const double g = 5;
        var outlet = ConsumerModel.FromMassFlowRate(2, g);
        var geometry = new PipeGeometry(1000, D, 0, 100,
        [
            new ElevationPoint(0, 0), new ElevationPoint(300, 20), new ElevationPoint(700, -10),
            new ElevationPoint(1000, 5)
        ]);
        var (graph, pipe) = Connect(outlet, geometry);

        new HydraulicSolver().Solve(graph);

        var expected = Pin;
        Assert.That(pipe.Pressures[0], Is.EqualTo(expected));
        for (var k = 0; k < pipe.SegmentCount; k++)
        {
            var dx = pipe.Coordinates[k + 1] - pipe.Coordinates[k];
            expected -= LaminarSlope * dx * g + Density * Gravity * (pipe.Heights[k + 1] - pipe.Heights[k]);
            Assert.That(pipe.Pressures[k + 1], Is.EqualTo(expected).Within(1e-3), $"point {k + 1}");
        }
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expected).Within(1e-3));

        // Residuals are checked segment by segment against the stored profile.
        var solver = new HydraulicSolver();
        Assert.That(solver.CheckResiduals(graph, new()), Is.True);
        var pressures = pipe.Pressures.ToArray();
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray();
        var shifted = pressures.ToArray();
        shifted[4] += 100;
        pipe.SetSteadyProfile(shifted, flows);
        Assert.That(HydraulicSolver.MeasureResiduals(graph).Pressure, Is.EqualTo(100).Within(1e-6));
        var unequal = flows.ToArray();
        unequal[3] += 1;
        pipe.SetSteadyProfile(pressures, unequal);
        Assert.That(HydraulicSolver.MeasureResiduals(graph).Mass, Is.EqualTo(1).Within(1e-6));
        Assert.That(solver.CheckResiduals(graph, new()), Is.False);
    }

    [Test]
    public void ReverseFlowProfile()
    {
        const double length = 1000, g = 5;
        var supply = ProducerModel.FromMassFlowRate(2, g, Mix, 300, Pin);
        var (graph, pipe) = Connect(supply, Horizontal(length, 100));

        new HydraulicSolver().Solve(graph);

        for (var k = 0; k < pipe.SegmentCount; k++)
            Assert.That(pipe.Steady().GetSegmentMassFlowRate(k), Is.EqualTo(-g).Within(1e-8));
        for (var i = 0; i <= pipe.SegmentCount; i++)
            Assert.That(pipe.Pressures[i], Is.EqualTo(Pin + LaminarSlope * pipe.Coordinates[i] * g).Within(1e-3));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(-g).Within(1e-8));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(pipe.InletFlow.MassFlowRate));
        Assert.That(graph.Nodes[0].Model!.CalcFlow.MassFlowRate, Is.EqualTo(-g).Within(1e-8));
    }

    [Test]
    public void NegativeInteriorPressureRejectsSolveBeforePublishingParallelPipe()
    {
        // The crest pressure is −84 005 Pa, although both segment means remain positive.
        var (graph, flat) = Connect(ConsumerModel.FromPressure(2, Pin), Horizontal(2000, 1000));
        var hill = new PipeModel(714, new PipeGeometry(2000, D, 0, 1000,
            [new(0, 0), new(1000, 130), new(2000, 0)]));
        hill.InletFlow = hill.OutletFlow = flat.InletFlow;
        graph.AddArc(hill, 1, 2);
        var before = States(graph);

        Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That(States(graph), Is.EqualTo(before));
        Assert.That(flat.HasProfile, Is.False);
        Assert.That(hill.HasProfile, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ProfileWriteFailureRestoresEarlierPipe(bool waveActive)
    {
        var (graph, pipe) = Connect(ConsumerModel.FromPressure(2, Pin), Horizontal(100, 10), PipeMode.Wave);
        var solver = new HydraulicSolver();
        var wave = pipe.NewWave();
        if (waveActive)
        {
            solver.Solve(graph);
            wave.Build(13 / wave.EstimateWaveSpeed());
            wave.Activate();
        }
        graph.AddArc(new RejectingPipe(714, pipe.InletFlow), 1, 2);
        var before = States(graph);
        var pressures = pipe.Pressures;

        Assert.Throws<ArithmeticException>(() => solver.Solve(graph));

        Assert.That(pipe.HasProfile, Is.EqualTo(waveActive));
        Assert.That(wave.IsFrozen, Is.EqualTo(waveActive));
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        Assert.That(States(graph), Is.EqualTo(before));
    }

    private sealed class RejectingPipe(long id, Flow initial) : IArcModel, ISegmentedArc
    {
        public long Id => id;
        public Flow InletFlow { get; set; } = initial;
        public Flow OutletFlow { get; set; } = initial;
        public int SegmentCount => 2;
        public bool HasProfile => false;
        public double GetOutletTemperature(double t) => t;
        public IFluidMixture GetOutletMixture(IFluidMixture mixture) => mixture;
        public ArcParameters SolveSegment(int segment, double p1, double p2, double g) => new(p1 - p2 - g, 1, -1, -1);
        public double GetSegmentZeroFlowSlope(int segment, double p1, double p2, double scale) => -1;
        public double GetPointPressure(int point) => throw new InvalidOperationException();
        public double GetSegmentMassFlowRate(int segment) => throw new InvalidOperationException();
        public void SetSteadyProfile(IReadOnlyList<double> pressures, IReadOnlyList<double> flows) =>
            throw new ArithmeticException();
        public void ClearProfile() { }
    }

    [Test]
    public void RestoreOnFailure()
    {
        var outlet = ConsumerModel.FromMassFlowRate(2, 1);
        var (graph, pipe) = Connect(outlet, Horizontal(100, 10));
        new HydraulicSolver().Solve(graph);
        var pressures = pipe.Pressures.ToArray();
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray();
        outlet.SetBoundary(1e5);
        var before = States(graph);

        Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That(States(graph), Is.EqualTo(before));
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        Assert.That(Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate), Is.EqualTo(flows));
    }

    [TestCase(false)]
    [TestCase(true)]
    [TestCase(true, true)]
    public void StaticFailureRestoresProfile(bool hadProfile, bool waveActive = false)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, 300));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var sink = ConsumerModel.FromMassFlowRate(3, 1);
        graph.AddNode(sink);
        var pipe = new PipeModel(713, Horizontal(100, 20), waveActive ? PipeMode.Wave : PipeMode.QuasiSteady,
            new PipeWall(0.005, 2e11, 0.3));
        var hook = new HookArc(714, 100);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(hook, 2, 3);
        var solver = new StaticSolver(new GraphInitializer(Properties), new HydraulicSolver(), new TransportSolver(Properties));
        if (hadProfile)
        {
            solver.Solve(graph);
            sink.SetBoundary(2);
        }
        if (waveActive)
        {
            var wave = pipe.NewWave();
            wave.Build(13 / wave.EstimateWaveSpeed());
            wave.Activate();
        }
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.HasProfile
            ? Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray()
            : [];
        var before = States(graph);
        using var cts = new CancellationTokenSource();
        hook.OnTransport = () =>
        {
            // The hydraulic pass has already stored a new profile when transport starts.
            Assert.That(pipe.HasProfile, Is.True);
            Assert.That(pipe.Steady().GetSegmentMassFlowRate(0), Is.EqualTo(hadProfile ? 2 : 1).Within(1e-8));
            cts.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => solver.Solve(graph, null, cts.Token));

        Assert.That(States(graph), Is.EqualTo(before));
        Assert.That(pipe.HasProfile, Is.EqualTo(hadProfile));
        Assert.That(pipe.HasWaveProfile, Is.EqualTo(waveActive));
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        if (hadProfile)
            Assert.That(Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate), Is.EqualTo(flows));
        else
            Assert.That(pipe.MassFlowRates, Is.Empty);
    }

    [Test]
    public void SnapshotSkipsFrozenWavePipe()
    {
        var outlet = ConsumerModel.FromMassFlowRate(2, 1);
        var (graph, pipe) = Connect(outlet, Horizontal(100, 10), PipeMode.Wave);
        new HydraulicSolver().Solve(graph);
        var wave = pipe.NewWave();
        wave.Build(10 / wave.EstimateWaveSpeed());
        wave.Activate();
        var snapshot = GraphSnapshot.Capture(graph);

        // A step changes the accepted wave layer after the capture; its rollback is the two layers.
        var ends = wave.PrepareStep();
        wave.CompleteStep(Pin, 0.5, (1 - ends.OutletFlow) / ends.OutletByOutlet, 1);
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.MassFlowRates.ToArray();

        snapshot.Restore(graph);

        Assert.That(wave.IsFrozen, Is.True);
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        Assert.That(pipe.MassFlowRates, Is.EqualTo(flows));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(1).Within(1e-8));
    }

    private static PipeGeometry Horizontal(double length, double segmentLength) =>
        new(length, D, 0, segmentLength, [new ElevationPoint(0, 0), new ElevationPoint(length, 0)]);

    private static Flow[] States(Graph graph) =>
        [.. graph.Nodes.Select(n => n.Model!.CalcFlow),
         .. graph.Arcs.SelectMany(a => new[] { a.Model!.InletFlow, a.Model.OutletFlow })];

    private static (Graph, PipeModel) Connect(INodeModel outlet, PipeGeometry geometry,
        PipeMode mode = PipeMode.QuasiSteady)
    {
        var inlet = ProducerModel.FromPressure(1, Pin, Mix, 300);
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        var pipe = new PipeModel(713, geometry, mode, mode == PipeMode.Wave ? new PipeWall(0.005, 2e11, 0.3) : null);
        graph.AddArc(pipe, 1, 2);
        inlet.CalcFlow = inlet.Flow.Bind(Properties);
        outlet.CalcFlow = new Flow(Pin, outlet.Flow.MassFlowRate, 300, Mix).Bind(Properties);
        pipe.InletFlow = new Flow(Pin, 0, 300, Mix).Bind(Properties);
        pipe.OutletFlow = pipe.InletFlow;
        return (graph, pipe);
    }

    private sealed class HookArc(long id, double resistance) : IArcModel, IHydraulicSolver
    {
        public Action? OnTransport { get; set; }
        public long Id => id;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }
        public ArcParameters SolveHydraulic() => new(
            InletFlow.Pressure - OutletFlow.Pressure - resistance * InletFlow.MassFlowRate, 1, -1, -resistance);
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public double GetOutletTemperature(double inletTemperature)
        {
            OnTransport?.Invoke();
            return inletTemperature;
        }
    }
}
