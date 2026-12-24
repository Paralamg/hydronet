using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;

using HydroNet.Solvers.Transport;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class CheckValveTests
{
    private const double High = 5e6, Low = 4.5e6;
    private static readonly HydraulicOptions Options = new() { PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-10 };

    [Test]
    public void ForwardDropFollowsLaw()
    {
        var (graph, valve) = Between(High, Low);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Options);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(ResistanceFlow()).Within(1e-8));
        Assert.That(solver.CheckResiduals(graph, Options), Is.True);
    }

    [Test]
    public void ReverseDropClosesExactly()
    {
        var (graph, valve) = Between(Low, High);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Options);

        AssertClosed(graph, valve);
        Assert.That(solver.CheckResiduals(graph, Options), Is.True);
    }

    [TestCase(High, Low)]
    [TestCase(Low, High)]
    public void StoredPositionDoesNotAffectResult(double start, double end)
    {
        var (first, opened) = Between(start, end);
        var (second, closed) = Between(start, end);
        ((ICheckValveArc)closed).SetClosed(true);

        new HydraulicSolver().Solve(first, Options);
        new HydraulicSolver().Solve(second, Options);

        Assert.That(closed.IsClosed, Is.EqualTo(opened.IsClosed));
        Assert.That(closed.InletFlow.MassFlowRate, Is.EqualTo(opened.InletFlow.MassFlowRate).Within(1e-8));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EqualPressuresDoNotSwitch(bool closed)
    {
        var (graph, valve) = Between(High, High);
        ((ICheckValveArc)valve).SetClosed(closed);
        var solver = new HydraulicSolver();
        solver.Diagnostics.Enabled = true;

        solver.Solve(graph, Options);

        Assert.That(solver.Diagnostics.StructureBuilds, Is.EqualTo(1));
        Assert.That(valve.IsClosed, Is.EqualTo(closed));
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
    }

    [Test]
    public void FailedSolveRestoresPosition()
    {
        var (graph, valve) = Between(Low, High);
        using var cancellation = new CancellationTokenSource();
        var hook = new HookArc(4, 2000);
        graph.AddArc(hook, 1, 2);
        Bind(graph);
        var before = States(graph);
        var closedDuringSolve = false;
        hook.OnSolve = () =>
        {
            if (!valve.IsClosed)
                return;
            closedDuringSolve = true;
            cancellation.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => new HydraulicSolver().Solve(graph, Options, cancellation.Token));

        Assert.That(closedDuringSolve, Is.True);
        Assert.That(valve.IsClosed, Is.False);
        Assert.That(States(graph), Is.EqualTo(before));
    }

    [Test]
    public void CoupledSolverClosesValve()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Low, Mix, Temperature));
        graph.AddNode(ProducerModel.FromPressure(2, High, Mix, Temperature));
        var valve = new CheckValveModel(3, 0.2, 100);
        graph.AddArc(valve, 1, 2);

        new StaticSolver(new GraphInitializer(Properties), new HydraulicSolver(), new TransportSolver(Properties)).Solve(graph);

        AssertClosed(graph, valve);
    }

    // A ring without demand cannot be peeled, so round-off may turn its feeding flow slightly negative.
    [Test]
    public void RoundOffFlowIntoIdleRingIsNotReverseFlow()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Mix, Temperature));
        for (var id = 2; id <= 4; id++)
            graph.AddNode(new JunctionModel(id));
        var valve = new CheckValveModel(10, 0.2, 100);
        graph.AddArc(valve, 1, 2);
        graph.AddArc(new LocalResistanceModel(11, 0.2, 3), 2, 3);
        graph.AddArc(new LocalResistanceModel(12, 0.2, 5), 3, 4);
        graph.AddArc(new LocalResistanceModel(13, 0.2, 7), 4, 2);
        Bind(graph, High - 1234.5);

        new HydraulicSolver().Solve(graph, Options);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.InletFlow.MassFlowRate, Is.InRange(0, 1e-9));
    }

    private static void AssertClosed(Graph graph, CheckValveModel valve)
    {
        Assert.That(valve.IsClosed, Is.True);
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.InletFlow.Pressure, Is.EqualTo(Low));
        Assert.That(valve.OutletFlow.Pressure, Is.EqualTo(High));
        Assert.That(graph.Nodes.Select(node => node.Model!.CalcFlow.MassFlowRate), Is.All.Zero);
    }

    private static double ResistanceFlow()
    {
        var (graph, resistance) = Between(High, Low, new LocalResistanceModel(3, 0.2, 100));
        new HydraulicSolver().Solve(graph, Options);
        return resistance.InletFlow.MassFlowRate;
    }

    private static (Graph Graph, CheckValveModel Valve) Between(double start, double end) =>
        Between(start, end, new CheckValveModel(3, 0.2, 100));

    private static (Graph Graph, T Arc) Between<T>(double start, double end, T arc) where T : ArcModel
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, start, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromPressure(2, end));
        graph.AddArc(arc, 1, 2);
        Bind(graph);
        return (graph, arc);
    }

    private static Flow[] States(Graph graph) =>
    [
        .. graph.Nodes.Select(node => node.Model!.CalcFlow),
        .. graph.Arcs.SelectMany(arc => new[] { arc.Model!.InletFlow, arc.Model.OutletFlow })
    ];
}
