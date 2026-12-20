using HydroNet.Abstractions.Solvers;
using HydroNet.Models;
using HydroNet.Network;
using HydroNet.Solvers.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.DynamicSolverTests;

namespace HydroNet.Solvers.Tests;

public class WavePreparationTests
{
    [TestCase(2)]
    [TestCase(int.MaxValue)]
    public void ScheduleCoversCellsOnce(int degree)
    {
        int[] counts = [0, 1, 8193, 2];
        var probes = counts.Select(n => new Probe(n)).ToArray();
        WavePreparationPlan.Build(probes.Select(p => p.Port()).ToArray(),
            probes.Select(p => p.Grid).ToArray(), degree).BeginStep(1, default);

        foreach (var probe in probes)
        {
            var visits = probe.Visits;
            Assert.That(visits, Is.All.EqualTo(1));
            Assert.That(probe.Finished, Is.True);
            Assert.That(probe.Boundaries, Is.EqualTo(probe.Starts.Where(i => i > 0).Order()));
        }
        Assert.That(probes[2].Boundaries, Is.Not.Empty);
    }

    [Test]
    public void MixedPortsKeepOrder()
    {
        var calls = new List<string>();
        var a = new Probe(8, calls, "A");
        var b = new Probe(9, calls, "B");
        WavePreparationPlan.Build([a.Port(), new OtherPort(calls), b.Port()], [a.Grid, b.Grid], 2, 1)
            .BeginStep(1, default);
        string[] expectedOrder = ["begin A", "finish A", "other", "begin B", "finish B"];
        Assert.That(calls, Is.EqualTo(expectedOrder));
    }

    [Test]
    public void InvalidDegree()
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        Assert.Catch<ArgumentException>(() => solver.Initialize(Line(false).Graph, Options(-1)));
    }

    [Test]
    public void ReinitializeReplacesPlan()
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        var old = Line(true);
        solver.Initialize(old.Graph, Options(2));
        var before = Bits(old.Graph, solver);
        var next = Line(false);
        solver.Initialize(next.Graph, Options(4));
        next.Outlet.SetBoundary(0);
        solver.Step(solver.TimeStep);
        Assert.That(Bits(old.Graph, solver)[..^1], Is.EqualTo(before[..^1]));
        Assert.That(solver.Grids, Has.Count.EqualTo(1));
    }

    [Test]
    public void SerialAndHybridMatch([Values(1, 2, 4, 6)] int degree, [Values] bool mixed)
    {
        var reference = Line(mixed);
        var actual = Line(mixed);
        var serial = new DynamicSolver(new HydraulicSolver());
        var hybrid = new DynamicSolver(new HydraulicSolver());
        serial.Initialize(reference.Graph, Options(1));
        hybrid.Initialize(actual.Graph, Options(degree));
        Assert.That(hybrid.PreparationBoundaryCount > 0, Is.EqualTo(degree > 1));
        reference.Outlet.SetBoundary(0);
        actual.Outlet.SetBoundary(0);
        for (var i = 0; i < 4; i++)
        {
            serial.Step(serial.TimeStep);
            hybrid.Step(hybrid.TimeStep);
            Assert.That(Bits(actual.Graph, hybrid), Is.EqualTo(Bits(reference.Graph, serial)));
            Assert.That(WarningBits(hybrid), Is.EqualTo(WarningBits(serial)));
        }
    }

    private static IEnumerable<long> WarningBits(DynamicSolver solver) =>
        solver.WaveSpeedWarnings.SelectMany(w => new[] { w.ArcId,
            BitConverter.DoubleToInt64Bits(w.FrozenWaveSpeed), BitConverter.DoubleToInt64Bits(w.CurrentWaveSpeed) });

    private static WaveOptions Options(int degree) =>
        new() { MaxSegmentLength = 2, MaxDegreeOfParallelism = degree, WaveSpeedTolerance = 0 };

    private static (Graph Graph, ConsumerModel Outlet) Line(bool mixed)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        double[] lengths = mixed ? [1, 3, 10000, 50] : [10000];
        for (var i = 0; i < lengths.Length; i++)
        {
            var outlet = ConsumerModel.FromMassFlowRate(i + 2, 10);
            graph.AddNode(outlet);
            graph.AddArc(WavePipe(i + 10, Horizontal(lengths[i], lengths[i])), 1, i + 2);
        }
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, (ConsumerModel)graph.Nodes[^1].Model!);
    }

    private sealed class OtherPort(List<string> calls) : ITwoPortArc
    {
        public void BeginStep(double timeStep) => calls.Add("other");
        public bool HasDecoupledEnds => false;
        public PortLinearization Linearize(double p, double q) => throw new NotSupportedException();
        public void Correct(double p, double q) => throw new NotSupportedException();
        public void CompleteStep() => throw new NotSupportedException();
    }

    private sealed class Probe(int count, List<string>? calls = null, string name = "") : IRangedWaveArc
    {
        public WaveGrid Grid => new(1, 1, 1, count, 0);
        public int[] Visits { get; } = new int[count];
        public List<int> Boundaries { get; } = [];
        public System.Collections.Concurrent.ConcurrentBag<int> Starts { get; } = [];
        public bool Finished { get; private set; }

        public WaveTwoPort Port()
        {
            var (graph, _) = Line(false);
            return new WaveTwoPort(graph.Arcs[0].Model!, this);
        }

        public void BeginPreparation() => calls?.Add($"begin {name}");
        public void PrepareRange(int start, int end)
        {
            Starts.Add(start);
            for (var i = start; i < end; i++)
                Interlocked.Increment(ref Visits[i]);
        }

        public void PrepareBoundary(int point) => Boundaries.Add(point);

        public WaveEnds FinishPreparation()
        {
            calls?.Add($"finish {name}");
            Finished = true;
            return default;
        }

        public bool IsWave => true;
        public bool IsFrozen => true;
        public bool HasDecoupledEnds => true;
        public double EstimateWaveSpeed() => 1;
        public WaveGrid Build(double timeStep) => Grid;
        public ISegmentedArc SteadyView => throw new NotSupportedException();
        public void SaveLayer() => throw new NotSupportedException();
        public void RestoreLayer() => throw new NotSupportedException();
        public double CurrentWaveSpeed() => 1;
        public void Activate() => throw new NotSupportedException();
        public WaveEnds PrepareStep() => throw new NotSupportedException();
        public void CompleteStep(double p, double g, double q, double h) => throw new NotSupportedException();
    }
}
