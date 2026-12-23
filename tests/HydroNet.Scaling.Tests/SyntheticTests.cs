using HydroNet.Models.Arcs;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class SyntheticTests
{
    private const double MinPressure = 0.3e6;
    private const double MaxPressure = 7.4e6;
    private const double SegmentLength = 500;

    private static readonly Oil[] Oils = [new(1, 860, 10e-6)];

    private static BuiltNetwork Build(int scale, int seed = 1) => Synthetic.Build(scale, seed, SegmentLength, Oils);

    [Test]
    public void ScaleOneIsLargerThanDruzhba() =>
        Assert.That(GridPoints(Build(1)),
            Is.GreaterThanOrEqualTo(1.3 * GridPoints(Druzhba.Build(Druzhba.MaxLevel, SegmentLength, Oils))));

    [TestCase(1, 2)]
    [TestCase(2, 4)]
    public void DoublingScaleDoublesSize(int scale, int twice)
    {
        var small = Build(scale).Stats;
        var large = Build(twice).Stats;

        Assert.Multiple(() =>
        {
            Assert.That((double)large.Arcs / small.Arcs, Is.EqualTo(2).Within(0.02));
            Assert.That((double)large.Stations / small.Stations, Is.EqualTo(2).Within(0.02));
            Assert.That((double)large.Pumps / small.Pumps, Is.EqualTo(2).Within(0.02));
            Assert.That(large.PipeLengthKm / small.PipeLengthKm, Is.EqualTo(2).Within(0.02));
            Assert.That(large.Rings, Is.GreaterThan(small.Rings));
        });
    }

    [Test]
    public void SameSeedSameGraph() => GraphAssert.Same(Build(2), Build(2));

    [Test]
    public void SeedDoesNotChangeElementCounts()
    {
        var first = Build(2);
        var second = Build(2, seed: 7);

        Assert.Multiple(() =>
        {
            Assert.That(second.Stats with { PipeLengthKm = 0 }, Is.EqualTo(first.Stats with { PipeLengthKm = 0 }));
            Assert.That(second.Stats.PipeLengthKm, Is.EqualTo(first.Stats.PipeLengthKm).Within(1e-6));
            Assert.That(GridPoints(second), Is.EqualTo(GridPoints(first)));
            Assert.That(second.ScenarioPumps, Has.Count.EqualTo(first.ScenarioPumps.Count));
        });
    }

    [Test]
    public void NetworkIsConnectedWithShortPipes()
    {
        var network = Build(4);

        Assert.Multiple(() =>
        {
            Assert.That(ReachableNodes(network.Graph), Is.EqualTo(network.Graph.Nodes.Count));
            Assert.That(network.Pipes.Values.Max(pipe => pipe.Pipe.Coordinates[^1]), Is.LessThanOrEqualTo(30_000));
            Assert.That(network.ScenarioPumps.Select(pump => pump.RelativeFrequency), Is.All.EqualTo(1.0));
        });
    }

    [Test]
    public void PipesAreSeparatedByLineValves()
    {
        var graph = Build(3).Graph;
        var arcs = graph.Nodes.ToDictionary(node => node.Id, _ => new List<Arc>());
        foreach (var arc in graph.Arcs)
        {
            arcs[arc.Start.Id].Add(arc);
            arcs[arc.End.Id].Add(arc);
        }

        // A node joining just two line pipes would make one unsectioned run of more than a pipe length. Station
        // piping is shorter than a kilometre.
        Assert.That(arcs.Values.Count(joined => joined.Count == 2 &&
            joined.All(arc => arc.Model is PipeModel pipe && pipe.Coordinates[^1] > 1000)), Is.Zero);
    }

    [Test]
    public void NonPositiveScaleIsRejected() => Assert.That(() => Build(0), Throws.InstanceOf<ArgumentException>());

    [TestCase(1, 1)]
    [TestCase(1, 2)]
    [TestCase(1, 42)]
    [TestCase(2, 1)]
    [TestCase(8, 1)]
    public void SolvesSteadyWithinPressureLimits(int scale, int seed)
    {
        var graph = Build(scale, seed).Graph;

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 200 });

        var pressures = graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure).ToArray();
        TestContext.Out.WriteLine($"min {pressures.Min():F0} Pa, max {pressures.Max():F0} Pa");
        Assert.Multiple(() =>
        {
            Assert.That(pressures.Min(), Is.GreaterThanOrEqualTo(MinPressure));
            Assert.That(pressures.Max(), Is.LessThanOrEqualTo(MaxPressure));
            // A pump must not work as a throttle: no running pump loses pressure.
            Assert.That(graph.Arcs.Where(arc => arc.Model is PumpModel && arc.Model.InletFlow.MassFlowRate > 1)
                .Min(arc => arc.Model!.OutletFlow.Pressure - arc.Model.InletFlow.Pressure), Is.GreaterThanOrEqualTo(0));
        });
    }

    private static int GridPoints(BuiltNetwork network) =>
        network.Pipes.Values.Sum(pipe => (int)Math.Ceiling(pipe.Pipe.Coordinates[^1] / SegmentLength) + 1);

    private static int ReachableNodes(Graph graph)
    {
        var neighbours = graph.Nodes.ToDictionary(node => node.Id, _ => new List<long>());
        foreach (var arc in graph.Arcs)
        {
            neighbours[arc.Start.Id].Add(arc.End.Id);
            neighbours[arc.End.Id].Add(arc.Start.Id);
        }

        var visited = new HashSet<long> { 1 };
        var queue = new Queue<long>([1]);
        while (queue.TryDequeue(out var id))
            foreach (var next in neighbours[id].Where(visited.Add))
                queue.Enqueue(next);

        return visited.Count;
    }
}
