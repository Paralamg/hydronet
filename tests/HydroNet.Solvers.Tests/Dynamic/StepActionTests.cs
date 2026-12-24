using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class StepActionTests
{
    private const long ValveId = 20, PumpId = 21, SourceId = 1, SinkId = 4;
    private static readonly HydraulicOptions Failing = new() { PressureAccuracy = 1e-6, MaxIterations = 1 };
    private static readonly OilPassport Heavy = Oil with { Id = 2, Density = 900 };

    /// <summary>Applies normally, but its inverse action throws.</summary>
    private sealed record BrokenUndoAction(long ArcId, bool Throws = false) : ArcAction<PumpModel>(ArcId)
    {
        protected override IArcAction Apply(PumpModel model) =>
            Throws ? throw new NotSupportedException("broken undo") : this with { Throws = true };
    }

    /// <summary>
    /// Producer — wave pipe — valve with a parallel hook arc — wave pipe — pressure consumer; a pump feeds a separate
    /// consumer from the node before the valve. One step is already made.
    /// </summary>
    private sealed class Line
    {
        public readonly ProducerModel Source = ProducerModel.FromPressure(SourceId, Pin, Mix, Temperature);
        public readonly ConsumerModel Sink = ConsumerModel.FromPressure(SinkId, Pin - 5e5);
        public readonly ValveModel Valve = new(ValveId, Diameter, 100);
        public readonly PumpModel Pump = new(PumpId, [200.0, -0.01, -2e-5]);
        public readonly HookArc Hook = new(22, 2000);
        public readonly PipeModel Upstream = WavePipe(7, Horizontal(5000, 1000));
        public readonly PipeModel Downstream = WavePipe(8, Horizontal(5000, 1000));
        public readonly Graph Graph = new();
        public readonly HydraulicSolver Hydraulic = new();
        public readonly DynamicSolver Solver;

        public Line(bool batches = false)
        {
            Graph.AddNode(Source);
            Graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
            Graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
            Graph.AddNode(Sink);
            Graph.AddNode(ConsumerModel.FromMassFlowRate(5, 100));
            Graph.AddArc(Upstream, SourceId, 2);
            Graph.AddArc(Valve, 2, 3);
            Graph.AddArc(Hook, 2, 3);
            Graph.AddArc(Downstream, 3, SinkId);
            Graph.AddArc(Pump, 2, 5);
            Bind(Graph);
            var properties = new OilPropertiesModel([Oil, Heavy]);
            foreach (var node in Graph.Nodes)
                node.Model!.CalcFlow = node.Model.CalcFlow.Bind(properties);
            foreach (var arc in Graph.Arcs)
            {
                arc.Model!.InletFlow = arc.Model.InletFlow.Bind(properties);
                arc.Model.OutletFlow = arc.Model.OutletFlow.Bind(properties);
            }
            new HydraulicSolver().Solve(Graph, Tight);
            Solver = new DynamicSolver(Hydraulic);
            Solver.Initialize(Graph, new WaveOptions { MaxSegmentLength = 1000, EnableBatchTracking = batches });
            Solver.Step(1, Tight);
        }

        public long[] State => Bits(Graph, Solver);
    }

    private static void AssertSameSteps(Line line, Line control, int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            line.Solver.Step(1, Tight);
            control.Solver.Step(1, Tight);
            Assert.That(line.State, Is.EqualTo(control.State), $"plain step {i + 1}");
        }
    }

    [TestCase(1)]
    [TestCase(5)]
    public void StepWithActionsEqualsAssignments(double timeStep)
    {
        var (line, control) = (new Line(), new Line());

        line.Solver.Step(timeStep, [new SetOpeningAction(ValveId, 0.2), new SetFrequencyAction(PumpId, 1.05),
            new SetPressureAction(SourceId, Pin + 1e5)], Tight);
        control.Valve.Opening = 0.2;
        control.Pump.RelativeFrequency = 1.05;
        control.Source.SetBoundary(Pin + 1e5);
        control.Solver.Step(timeStep, Tight);

        Assert.That(line.State, Is.EqualTo(control.State));
        Assert.That(line.State, Is.Not.EqualTo(new Line().State), "the actions change the flow");
        AssertSameSteps(line, control, 5);
    }

    // Ten decrements of 0.1 end at 1.4e-16 instead of zero; the valve must close with the default tolerances.
    [Test]
    public void ClosingRampEndsClosed()
    {
        var line = new Line();
        var opening = 1.0;

        for (var i = 0; i < 10; i++)
        {
            opening -= 0.1;
            line.Solver.Step(1, [new SetOpeningAction(ValveId, opening)]);
        }

        Assert.That(opening, Is.Not.Zero);
        Assert.That(line.Valve.IsClosed, Is.True);
        Assert.That(line.Valve.InletFlow.MassFlowRate, Is.Zero);
    }

    [Test]
    public void FailedStepRestoresControls()
    {
        var (line, control) = (new Line(), new Line());
        var before = line.State;
        Assert.That(line.Valve.InletFlow.MassFlowRate, Is.Positive, "the closure cuts a real flow");

        Assert.Throws<InvalidOperationException>(() => line.Solver.Step(1,
            [new SetOpeningAction(ValveId, 0), new SetPressureAction(SourceId, Pin + 1e5)], Failing));

        Assert.That(line.Valve.Opening, Is.EqualTo(1));
        Assert.That(line.Source.Flow.Pressure, Is.EqualTo(Pin));
        Assert.That(line.State, Is.EqualTo(before));
        AssertSameSteps(line, control, 3);
        Assert.That(line.Valve.InletFlow.MassFlowRate, Is.Positive);
    }

    [Test]
    public void BrokenUndoDoesNotStopStepRollback()
    {
        var (line, control) = (new Line(), new Line());
        var before = line.State;

        var error = Assert.Throws<AggregateException>(() => line.Solver.Step(1, [new SetOpeningAction(ValveId, 0),
            new BrokenUndoAction(PumpId), new SetPressureAction(SourceId, Pin + 1e5)], Failing))!;

        Assert.That(error.InnerExceptions.Select(e => e.GetType()),
            Is.EqualTo(new[] { typeof(InvalidOperationException), typeof(NotSupportedException) }));
        Assert.That(line.Valve.Opening, Is.EqualTo(1));
        Assert.That(line.Source.Flow.Pressure, Is.EqualTo(Pin));
        Assert.That(line.State, Is.EqualTo(before));
        AssertSameSteps(line, control, 1);
    }

    [Test]
    public void CancelledStepRestoresControls()
    {
        var (line, control) = (new Line(), new Line());
        var before = line.State;
        var outlet = line.Upstream.OutletFlow.Pressure;
        using var during = new CancellationTokenSource();
        line.Hook.OnSolve = () =>
        {
            if (line.Upstream.OutletFlow.Pressure != outlet)
                during.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() =>
            line.Solver.Step(1, [new SetOpeningAction(ValveId, 0)], Tight, during.Token));

        Assert.That(during.IsCancellationRequested, Is.True, "cancelled after the first inner step was written");
        Assert.That(line.Valve.Opening, Is.EqualTo(1));
        Assert.That(line.State, Is.EqualTo(before));
        line.Hook.OnSolve = null;
        AssertSameSteps(line, control, 2);
    }

    [Test]
    public void RetryAfterFailureEqualsCleanStep()
    {
        var (line, control) = (new Line(), new Line());
        IModelAction[] actions = [new SetOpeningAction(ValveId, 0), new SetMassFlowRateAction(5, 50)];

        Assert.Throws<InvalidOperationException>(() => line.Solver.Step(1, actions, Failing));
        line.Solver.Step(1, actions, Tight);
        control.Solver.Step(1, actions, Tight);

        Assert.That(line.State, Is.EqualTo(control.State));
        Assert.That(line.Valve.IsClosed, Is.True);
        Assert.That(line.Valve.InletFlow.MassFlowRate, Is.Zero);
        AssertSameSteps(line, control, 2);
    }

    [Test]
    public void RejectedActionKeepsState()
    {
        var (line, control) = (new Line(), new Line());
        var before = line.State;

        Assert.Throws<ArgumentException>(() => line.Solver.Step(1,
            [new SetOpeningAction(ValveId, 0.5), new SetPressureAction(5, 1e5)], Tight));

        Assert.That(line.Valve.Opening, Is.EqualTo(1));
        Assert.That(line.State, Is.EqualTo(before));
        AssertSameSteps(line, control, 1);
    }

    [Test]
    public void CloseAndOpenInOneListKeepsStructure()
    {
        var (line, control) = (new Line(), new Line());
        var system = line.Hydraulic.System;

        line.Solver.Step(1, [new SetOpeningAction(ValveId, 0), new SetOpeningAction(ValveId, 1)], Tight);
        control.Solver.Step(1, Tight);

        Assert.That(line.Hydraulic.System, Is.SameAs(system));
        Assert.That(line.State, Is.EqualTo(control.State));
    }

    [Test]
    public void FailedSupplyChangeIsNotTransported()
    {
        var (line, control, changed) = (new Line(batches: true), new Line(batches: true), new Line(batches: true));
        IModelAction supply = new SetSupplyAction(SourceId, new OilMixture([(Heavy, 1)]), Temperature + 5);

        Assert.Throws<InvalidOperationException>(() =>
            line.Solver.Step(1, [supply, new SetOpeningAction(ValveId, 0)], Failing));
        changed.Solver.Step(1, [supply], Tight);

        AssertSameSteps(line, control, 3);
        Assert.That(Profile(line), Is.EqualTo(Profile(control)));
        Assert.That(line.Source.Flow, Is.EqualTo(control.Source.Flow));
        Assert.That(Profile(changed), Has.Length.EqualTo(2), "an accepted supply change enters the pipe");

        static (double, double, double, double)[] Profile(Line line) =>
        [
            .. line.Solver.GetBatchProfile(7).Batches.Select(b =>
                (b.Start, b.End, b.Batch.Mass, b.Batch.Fluid.Temperature))
        ];
    }

    [Test]
    public void SupplyChangeIsIgnoredWithoutBatchTracking()
    {
        var (line, control) = (new Line(), new Line());

        line.Solver.Step(1, [new SetSupplyAction(SourceId, new OilMixture([(Heavy, 1)]), Temperature + 5)], Tight);
        control.Solver.Step(1, Tight);

        Assert.That(line.State, Is.EqualTo(control.State));
        AssertSameSteps(line, control, 3);
    }

    [Test]
    public void NullActionsAreRejected() =>
        Assert.Throws<ArgumentNullException>(() => new Line().Solver.Step(1, (IReadOnlyList<IModelAction>)null!));

    [Test]
    public void UninitializedSolverKeepsControls()
    {
        var solver = new DynamicSolver(new HydraulicSolver());

        Assert.Throws<InvalidOperationException>(() => solver.Step(1, [new SetOpeningAction(ValveId, 0)]));
    }
}
