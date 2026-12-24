using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class PumpRampStepTests
{
    private const long PumpId = 21;
    private static readonly HydraulicOptions Failing = new() { PressureAccuracy = 1e-6, MaxIterations = 1 };

    /// <summary>
    /// Source — wave pipe — pump with a bypass check valve — wave pipe — sink at a lower pressure; a hook arc joins the
    /// source and the sink and does not affect the rest.
    /// </summary>
    private sealed class Line
    {
        public readonly PumpModel Pump = new(PumpId, [200.0, -0.01, -2e-5]);
        public readonly CheckValveModel Bypass = new(22, Diameter, 3);
        public readonly HookArc Hook = new(23, 2000);
        public readonly Graph Graph = new();
        public readonly DynamicSolver Solver = new(new HydraulicSolver());

        public Line(params IModelAction[] beforeInitialize)
        {
            Graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
            Graph.AddNode(new JunctionModel(2));
            Graph.AddNode(new JunctionModel(3));
            Graph.AddNode(ConsumerModel.FromPressure(4, Pin - 2e5));
            Graph.AddArc(WavePipe(7, Horizontal(5000, 500)), 1, 2);
            Graph.AddArc(Pump, 2, 3);
            Graph.AddArc(Bypass, 2, 3);
            Graph.AddArc(WavePipe(8, Horizontal(5000, 500)), 3, 4);
            Graph.AddArc(Hook, 1, 4);
            DynamicSolverTests.Bind(Graph);
            Graph.Apply(beforeInitialize);
            new HydraulicSolver().Solve(Graph, Tight);
            Solver.Initialize(Graph, new WaveOptions { MaxSegmentLength = 500 });
        }

        public (long[], PumpControl, bool) State => (Bits(Graph, Solver), Pump.Control, Bypass.IsClosed);
    }

    private static void AssertSame(Line line, (long[] Bits, PumpControl Control, bool Closed) expected)
    {
        var (bits, control, closed) = line.State;
        Assert.That(bits, Is.EqualTo(expected.Bits));
        Assert.That(control, Is.EqualTo(expected.Control));
        Assert.That(closed, Is.EqualTo(expected.Closed));
    }

    [Test]
    public void RampDoesNotDependOnUserStep()
    {
        var (whole, split) = (new Line(), new Line());

        whole.Solver.Step(6, [new StopPumpAction(PumpId, 4)], Tight);
        split.Solver.Step(1, [new StopPumpAction(PumpId, 4)], Tight);
        for (var i = 0; i < 5; i++)
            split.Solver.Step(1, Tight);

        AssertSame(whole, split.State);
        Assert.That(whole.Pump.IsClosed, Is.True);
    }

    [Test]
    public void FrequencyIsTakenAtTheEndOfInnerStep()
    {
        var line = new Line();
        Assert.That(line.Solver.TimeStep, Is.LessThan(1));

        line.Solver.Step(line.Solver.TimeStep, [new StopPumpAction(PumpId, 4)], Tight);

        Assert.That(line.Pump.RelativeFrequency, Is.EqualTo(1 - line.Solver.TimeStep / 4).Within(1e-12));
    }

    [Test]
    public void StoppedPumpHandsFlowToBypassAndRestarts()
    {
        var line = new Line();
        Assert.That(line.Bypass.IsClosed, Is.True);

        line.Solver.Step(60, [new StopPumpAction(PumpId, 4)], Tight);

        Assert.That((line.Pump.InletFlow.MassFlowRate, line.Pump.OutletFlow.MassFlowRate), Is.EqualTo((0.0, 0.0)));
        Assert.That(line.Bypass.InletFlow.MassFlowRate, Is.Positive);

        line.Solver.Step(1, [new StartPumpAction(PumpId, 0)], Tight);

        Assert.That(line.Pump.InletFlow.MassFlowRate, Is.Positive);
        Assert.That(line.Bypass.IsClosed, Is.True);
    }

    [Test]
    public void FailedStepRestoresRamp()
    {
        var (line, control) = (new Line(), new Line());
        foreach (var each in new[] { line, control })
            each.Solver.Step(1, [new StopPumpAction(PumpId, 4)], Tight);
        var before = line.State;

        Assert.Throws<InvalidOperationException>(() =>
            line.Solver.Step(2, [new StartPumpAction(PumpId, 3)], Failing));

        AssertSame(line, before);
        for (var i = 0; i < 3; i++)
        {
            line.Solver.Step(1, Tight);
            control.Solver.Step(1, Tight);
            AssertSame(line, control.State);
        }
    }

    [Test]
    public void CancelledStepRestoresRampAndValve()
    {
        var (line, control) = (new Line(), new Line());
        var before = line.State;
        var pressure = line.Graph.Nodes[1].Model!.CalcFlow.Pressure;
        using var cancellation = new CancellationTokenSource();
        line.Hook.OnSolve = () =>
        {
            if (line.Graph.Nodes[1].Model!.CalcFlow.Pressure != pressure && !line.Bypass.IsClosed)
                cancellation.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() =>
            line.Solver.Step(10, [new StopPumpAction(PumpId, 2)], Tight, cancellation.Token));

        AssertSame(line, before);
        line.Hook.OnSolve = null;
        line.Solver.Step(10, [new StopPumpAction(PumpId, 2)], Tight);
        control.Solver.Step(10, [new StopPumpAction(PumpId, 2)], Tight);
        AssertSame(line, control.State);
        Assert.That(line.Bypass.IsClosed, Is.False);
    }

    [Test]
    public void RampWithoutWavePipes()
    {
        var graph = new Graph();
        var pump = new PumpModel(PumpId, [200.0, -0.01, -2e-5]);
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromPressure(2, Pin));
        graph.AddArc(pump, 1, 2);
        DynamicSolverTests.Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });

        solver.Step(2, [new StopPumpAction(PumpId, 4)], Tight);

        Assert.That(pump.RelativeFrequency, Is.EqualTo(0.5));
    }

    [Test]
    public void InitializeDoesNotAdvanceRamp()
    {
        var line = new Line(new StopPumpAction(PumpId, 4));

        Assert.That(line.Pump.Control, Is.EqualTo(new PumpControl(1, 1, 0, 4, 0, true)));
    }
}
