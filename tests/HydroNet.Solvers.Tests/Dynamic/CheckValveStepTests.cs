using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class CheckValveStepTests
{
    private const double Resistance = 100;

    [Test]
    public void ReversalClosesInTheSameInnerStep()
    {
        var checkValve = new CheckValveModel(20, Diameter, Resistance);
        var gate = new ValveModel(20, Diameter, Resistance);
        var (solver, sink) = Line(checkValve);
        var (control, controlSink) = Line(gate);
        sink.SetBoundary(Pin + 5e5);
        controlSink.SetBoundary(Pin + 5e5);

        while (!checkValve.IsClosed && solver.Time < 60)
        {
            solver.Step(solver.TimeStep, Tight);
            Assert.That(checkValve.InletFlow.MassFlowRate, Is.GreaterThanOrEqualTo(0));
            if (checkValve.IsClosed)
                gate.Opening = 0;
            control.Step(control.TimeStep, Tight);
        }

        Assert.That(checkValve.IsClosed, Is.True);
        Assert.That(checkValve.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(checkValve.InletFlow.Pressure, Is.EqualTo(gate.InletFlow.Pressure).Within(1e-3));
        Assert.That(checkValve.OutletFlow.Pressure, Is.EqualTo(gate.OutletFlow.Pressure).Within(1e-3));
        Assert.That(checkValve.OutletFlow.Pressure, Is.GreaterThan(checkValve.InletFlow.Pressure));
    }

    [Test]
    public void ReversedPressureDropReopens()
    {
        var valve = new CheckValveModel(20, Diameter, Resistance);
        var (solver, sink) = Line(valve);
        sink.SetBoundary(Pin + 5e5);
        solver.Step(30, Tight);
        Assert.That(valve.IsClosed, Is.True);

        sink.SetBoundary(Pin - 5e5);
        solver.Step(60, Tight);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.InletFlow.MassFlowRate, Is.Positive);
    }

    // With the valve still closed the withdrawal would pull the pipe behind it far below zero.
    [Test]
    public void IntermediateNegativePressureIsNotRejected()
    {
        var gate = new ValveModel(20, Diameter, 3) { Opening = 0 };
        var (control, controlDemand) = Withdrawal(gate);
        controlDemand.SetBoundary(1500);
        Assert.Throws<InvalidOperationException>(() => control.Step(control.TimeStep, Tight));

        var valve = new CheckValveModel(20, Diameter, 3);
        ((ICheckValveArc)valve).SetClosed(true);
        var (solver, demand) = Withdrawal(valve);
        Assert.That(valve.IsClosed, Is.True, "equal pressures keep the valve closed");
        demand.SetBoundary(1500);

        solver.Step(solver.TimeStep, Tight);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.InletFlow.MassFlowRate, Is.Positive);
    }

    private static (DynamicSolver Solver, ConsumerModel Sink) Line(ArcModel arc)
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromPressure(4, Pin - 5e5);
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(sink);
        graph.AddArc(WavePipe(7, Horizontal(5000, 1000)), 1, 2);
        graph.AddArc(arc, 2, 3);
        graph.AddArc(WavePipe(8, Horizontal(5000, 1000)), 3, 4);
        return (Start(graph), sink);
    }

    /// <summary>Source — arc — node with a withdrawal — wave pipe — equal pressure.</summary>
    private static (DynamicSolver Solver, ConsumerModel Demand) Withdrawal(ArcModel arc)
    {
        var graph = new Graph();
        var demand = ConsumerModel.FromMassFlowRate(2, 0);
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(demand);
        graph.AddNode(ConsumerModel.FromPressure(3, Pin));
        graph.AddArc(arc, 1, 2);
        graph.AddArc(WavePipe(7, Horizontal(5000, 1000)), 2, 3);
        return (Start(graph), demand);
    }

    private static DynamicSolver Start(Graph graph)
    {
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        return solver;
    }
}
