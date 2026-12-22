using HydroNet.Models.Arcs;
using HydroNet.Network;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class DruzhbaTests
{
    private const double MinPressure = 0.3e6;
    private const double MaxPressure = 7.4e6;

    private static BuiltNetwork Build(int level) => Druzhba.Build(level, 500, [new Oil(1, 860, 10e-6)]);

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void LevelIsConnectedAndGrows(int level)
    {
        var network = Build(level);

        Assert.That(ReachableNodes(network.Graph), Is.EqualTo(network.Graph.Nodes.Count));
        if (level == 1)
            return;

        var previous = Build(level - 1).Stats;
        Assert.Multiple(() =>
        {
            Assert.That(network.Stats.Arcs, Is.GreaterThan(previous.Arcs));
            Assert.That(network.Stats.PipeLengthKm, Is.GreaterThan(previous.PipeLengthKm));
        });
    }

    [Test]
    public void FullNetworkMatchesOpenDataScale()
    {
        var network = Build(Druzhba.MaxLevel);
        var stats = network.Stats;

        Assert.Multiple(() =>
        {
            Assert.That(stats.PipeLengthKm, Is.InRange(9000, 11000));
            Assert.That(stats.Stations, Is.InRange(50, 55));
            Assert.That(stats.Rings, Is.GreaterThan(0));
            Assert.That(stats.Rings, Is.EqualTo(Druzhba.TwoStringLegs(Druzhba.MaxLevel)));
            Assert.That(stats.ClosedValves, Is.EqualTo(7 * stats.Stations));
            Assert.That(network.Pipes.Values.Max(pipe => pipe.Pipe.Coordinates[^1]), Is.LessThanOrEqualTo(30_000));
            // One scenario pump per about 1000 km of the route between stations.
            Assert.That(network.ScenarioPumps, Has.Count.EqualTo(5));
            Assert.That(network.ScenarioPumps.Select(pump => pump.RelativeFrequency), Is.All.EqualTo(1.0));
        });
    }

    [Test]
    public void SameArgumentsGiveSameGraph() => GraphAssert.Same(Build(Druzhba.MaxLevel), Build(Druzhba.MaxLevel));

    [TestCase(0)]
    [TestCase(5)]
    public void UnknownLevelIsRejected(int level) =>
        Assert.That(() => Build(level), Throws.InstanceOf<ArgumentException>());

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void LevelSolvesSteadyWithinPressureLimits(int level) => AssertPressureLimits(level);

    [Test]
    public void LevelFourSolvesSteadyWithinPressureLimits() => AssertPressureLimits(4);

    private static void AssertPressureLimits(int level)
    {
        var graph = Build(level).Graph;

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 200 });

        var pressures = graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure).ToArray();
        TestContext.Out.WriteLine($"level {level}: min {pressures.Min():F0} Pa, max {pressures.Max():F0} Pa");
        var frequencies = graph.Arcs.Select(arc => arc.Model).OfType<PumpModel>()
            .Select(pump => pump.RelativeFrequency).ToArray();
        TestContext.Out.WriteLine($"frequencies {frequencies.Min():F3}..{frequencies.Max():F3}");
        Assert.Multiple(() =>
        {
            Assert.That(pressures.Min(), Is.GreaterThanOrEqualTo(MinPressure));
            Assert.That(pressures.Max(), Is.LessThanOrEqualTo(MaxPressure));
            // A pump must not work as a throttle: no running pump loses pressure.
            Assert.That(graph.Arcs.Where(arc => arc.Model is PumpModel && arc.Model.InletFlow.MassFlowRate > 1)
                .Min(arc => arc.Model!.OutletFlow.Pressure - arc.Model.InletFlow.Pressure), Is.GreaterThanOrEqualTo(0));
        });
    }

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
