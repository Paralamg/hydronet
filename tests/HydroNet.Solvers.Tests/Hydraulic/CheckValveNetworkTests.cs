using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class CheckValveNetworkTests
{
    private const double High = 5e6, Low = 4.5e6;
    private static readonly HydraulicOptions Options = new() { PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-10 };

    /// <summary>Open, it lets the flow back at a forward drop; closed, it sees a drop that must open it.</summary>
    private sealed class ContraryValve(long id) : ICheckValveArc, IArcModel, IHydraulicSolver
    {
        public long Id => id;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }
        public bool IsClosed { get; private set; }
        public void SetClosed(bool closed) => IsClosed = closed;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;

        public ArcParameters SolveHydraulic() =>
            new(InletFlow.Pressure - OutletFlow.Pressure - 1e4 * (InletFlow.MassFlowRate + 100), 1, -1, -1e4);
    }

    [Test]
    public void SeriesUnderReverseDrop()
    {
        var graph = Graph(ProducerModel.FromPressure(1, Low, Mix, Temperature), new JunctionModel(2),
            ProducerModel.FromPressure(3, High, Mix, Temperature));
        var first = Valve(graph, 10, 1, 2);
        var second = Valve(graph, 11, 2, 3);

        Solve(graph);

        Assert.That(first.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(second.InletFlow.MassFlowRate, Is.Zero);
    }

    [Test]
    public void ParallelValves()
    {
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature), ConsumerModel.FromPressure(2, Low));
        var forward = Valve(graph, 10, 1, 2);
        var backward = Valve(graph, 11, 2, 1);

        Solve(graph);

        Assert.That((forward.IsClosed, backward.IsClosed), Is.EqualTo((false, true)));
        Assert.That(forward.InletFlow.MassFlowRate, Is.Positive);
    }

    [Test]
    public void RingOfValves()
    {
        double[]? expected = null;
        for (var mask = 0; mask < 8; mask++)
        {
            var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature),
                ConsumerModel.FromMassFlowRate(2, 100), ConsumerModel.FromMassFlowRate(3, 100));
            var valves = new[] { Valve(graph, 10, 1, 2), Valve(graph, 11, 2, 3), Valve(graph, 12, 3, 1) };
            for (var i = 0; i < 3; i++)
                ((ICheckValveArc)valves[i]).SetClosed((mask >> i & 1) == 1);

            Solve(graph);

            var flows = valves.Select(valve => valve.InletFlow.MassFlowRate).ToArray();
            expected ??= flows;
            Assert.That(flows, Is.EqualTo(expected).Within(1e-6), $"initial positions {mask}");
        }

        Assert.That(expected, Is.EqualTo(new[] { 200.0, 100, 0 }).Within(1e-6));
    }

    [Test]
    public void DemandBetweenValves()
    {
        var graph = Graph(ProducerModel.FromPressure(1, Low, Mix, Temperature), ConsumerModel.FromMassFlowRate(2, 100),
            ProducerModel.FromPressure(3, High, Mix, Temperature));
        var first = Valve(graph, 10, 1, 2);
        var second = Valve(graph, 11, 2, 3);

        Solve(graph);

        Assert.That(first.InletFlow.MassFlowRate, Is.EqualTo(100).Within(1e-9));
        Assert.That(second.IsClosed, Is.True);
    }

    [Test]
    public void TwoDemandsBetweenValves()
    {
        var graph = Graph(ProducerModel.FromPressure(1, Low, Mix, Temperature), ConsumerModel.FromMassFlowRate(2, 100),
            ProducerModel.FromPressure(3, High, Mix, Temperature), ConsumerModel.FromMassFlowRate(4, 50));
        CheckValveModel[] valves =
        [
            Valve(graph, 10, 1, 2), Valve(graph, 11, 2, 3), Valve(graph, 20, 1, 4), Valve(graph, 21, 4, 3)
        ];

        Solve(graph);

        Assert.That(valves.Select(valve => valve.InletFlow.MassFlowRate), Is.EqualTo(new[] { 100.0, 0, 50, 0 }).Within(1e-9));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StoredClosedValveOpensForNewDemand(bool dynamic)
    {
        var demand = ConsumerModel.FromMassFlowRate(2, 0);
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature), demand);
        var valve = Valve(graph, 10, 1, 2);
        Solve(graph);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        ((ICheckValveArc)valve).SetClosed(true);

        demand.SetBoundary(100);
        if (dynamic)
            solver.Step(1, Options);
        else
            new HydraulicSolver().Solve(graph, Options);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(100).Within(1e-9));
    }

    [Test]
    public void IsolatedPartNamesValve()
    {
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature),
            ProducerModel.FromMassFlowRate(2, 100, Mix, Temperature));
        var valve = Valve(graph, 3, 1, 2);
        Bind(graph);

        Assert.That(() => new HydraulicSolver().Solve(graph, Options),
            Throws.ArgumentException.With.Message.Contains("обратные клапаны 3"));

        Assert.That(valve.IsClosed, Is.False);
    }

    // Two parts fail for different reasons: the valve must not be blamed for a part it does not touch.
    [Test]
    public void PartCutWithoutValvesKeepsItsMessage()
    {
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature), new JunctionModel(2));
        graph.AddArc(new ValveModel(3, 0.2) { Opening = 0 }, 1, 2);
        Bind(graph);

        Assert.That(() => new HydraulicSolver().Solve(graph, Options),
            Throws.ArgumentException.With.Message.Not.Contains("обратн"));
    }

    [Test]
    public void CyclingValveIsReported()
    {
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature), ConsumerModel.FromPressure(2, High - 1e5));
        var valve = new ContraryValve(77);
        graph.AddArc(valve, 1, 2);
        Bind(graph);
        var before = (valve.InletFlow, valve.OutletFlow, graph.Nodes[0].Model!.CalcFlow);

        Assert.That(() => new HydraulicSolver().Solve(graph, Options),
            Throws.InvalidOperationException.With.Message.Contains("77").And.Message.Contains("12 проходов"));

        Assert.That(valve.IsClosed, Is.False);
        Assert.That((valve.InletFlow, valve.OutletFlow, graph.Nodes[0].Model!.CalcFlow), Is.EqualTo(before));
    }

    [Test]
    public void CyclingValveRejectsStep()
    {
        var graph = Graph(ProducerModel.FromPressure(1, High, Mix, Temperature), ConsumerModel.FromPressure(2, High - 1e5));
        var valve = new ContraryValve(77);
        graph.AddArc(valve, 1, 2);
        Bind(graph);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        var before = Bits(graph, solver);

        Assert.Throws<InvalidOperationException>(() => solver.Step(1, Options));

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(Bits(graph, solver), Is.EqualTo(before));
    }

    private static Graph Graph(params INodeModel[] nodes)
    {
        var graph = new Graph();
        foreach (var node in nodes)
            graph.AddNode(node);
        return graph;
    }

    private static CheckValveModel Valve(Graph graph, long id, long start, long end)
    {
        var valve = new CheckValveModel(id, 0.2, 100);
        graph.AddArc(valve, start, end);
        return valve;
    }

    private static void Solve(Graph graph)
    {
        Bind(graph);
        var solver = new HydraulicSolver();
        solver.Solve(graph, Options);

        Assert.That(solver.CheckResiduals(graph, Options), Is.True);
        foreach (var valve in graph.Arcs.Select(arc => arc.Model).OfType<CheckValveModel>())
            if (valve.IsClosed)
                Assert.That(valve.InletFlow.Pressure - valve.OutletFlow.Pressure, Is.LessThanOrEqualTo(Options.PressureAccuracy));
            else
                Assert.That(valve.InletFlow.MassFlowRate, Is.GreaterThanOrEqualTo(0));
    }
}
