using HydroNet.Models.Arcs;
using HydroNet.Network;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class StationBuilderTests
{
    private const double Diameter = 1.0;
    private const double MassFlow = 700;
    private const double SupplyPressure = 0.8e6;
    private const double Density = 860;

    private static BuiltNetwork BuildLine()
    {
        var builder = new NetworkBuilder(500, [new Oil(1, Density, 10e-6)]);
        var supply = builder.Supply(0, SupplyPressure);
        var (inlet, outlet) = StationBuilder.Intermediate(builder, 0, Diameter);
        var delivery = builder.Delivery(0, MassFlow);
        builder.Pipe(supply, inlet, 1000, Diameter, 0.012, 0, 0, 0);
        builder.Pipe(outlet, delivery, 1000, Diameter, 0.012, 0, 0, 1);
        return builder.Build();
    }

    [Test]
    public void IntermediateStationCounts()
    {
        var stats = BuildLine().Stats;

        Assert.Multiple(() =>
        {
            Assert.That(stats.Stations, Is.EqualTo(1));
            Assert.That(stats.Pumps, Is.EqualTo(4));
            Assert.That(stats.ClosedValves, Is.EqualTo(7));
            Assert.That(stats.Rings, Is.Zero);
        });
    }

    [Test]
    public void StationSolvesSteadyWithDeadEnds()
    {
        var graph = BuildLine().Graph;

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 200 });

        foreach (var arc in graph.Arcs)
            if (arc.Model is ValveModel { IsClosed: true } valve)
                Assert.That(valve.InletFlow.MassFlowRate, Is.Zero, $"valve {arc.Id}");

        // Arc order follows the station scheme, so the fourth pump is the standby one.
        var pumps = graph.Arcs.Where(arc => arc.Model is PumpModel).ToArray();
        Assert.That(Math.Abs(pumps[3].Model!.InletFlow.MassFlowRate), Is.LessThanOrEqualTo(1e-6));

        // Pump-house discharge: third pump -> spool -> discharge valve -> node before the regulators.
        var node = pumps[2].End;
        for (var step = 0; step < 2; step++)
            node = graph.Arcs.Single(arc => arc.Start == node).End;
        var q = MassFlow / Density * 3600;
        var head = 260 - 1.1e-6 * q * q;
        var expected = SupplyPressure + 3 * Density * 9.81 * head;
        Assert.That(node.Model!.CalcFlow.Pressure, Is.EqualTo(expected).Within(2).Percent);
    }

    [Test]
    public void BuildIsDeterministic()
    {
        var first = BuildLine().Graph;
        var second = BuildLine().Graph;

        Assert.Multiple(() =>
        {
            Assert.That(Nodes(second), Is.EqualTo(Nodes(first)));
            Assert.That(Arcs(second), Is.EqualTo(Arcs(first)));
        });
    }

    private static IEnumerable<(long, string)> Nodes(Graph graph) =>
        graph.Nodes.Select(node => (node.Id, node.Model!.GetType().Name)).ToArray();

    private static IEnumerable<(long, long, long, string)> Arcs(Graph graph) =>
        graph.Arcs.Select(arc => (arc.Id, arc.Start.Id, arc.End.Id, arc.Model!.GetType().Name)).ToArray();
}
