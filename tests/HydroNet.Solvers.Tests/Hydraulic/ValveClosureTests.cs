using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Tests.Dynamic;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class ValveClosureTests
{
    private const double High = 5e6;
    private const double Low = 4.5e6;
    private static readonly OilPassport Passport = new(1, 1, 850, 101325, null,
        new ViscosityData.Constant(8e-7), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Passport]);
    private static readonly OilMixture Oil = new([(Passport, 1)]);
    private static readonly HydraulicOptions Tight = new() { PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-10 };

    [TestCase(true)]
    [TestCase(false)]
    public void SteadyClosureAndReopening(bool forward)
    {
        var graph = PressureGraph();
        var valve = new ValveModel(3, 0.2, 100);
        graph.AddArc(valve, forward ? 1 : 2, forward ? 2 : 1);
        Fill(graph);
        var solver = new HydraulicSolver();
        solver.Solve(graph, Tight);
        var initial = valve.InletFlow.MassFlowRate;
        Assert.That(initial, forward ? Is.Positive : Is.Negative);

        valve.Opening = 0;

        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(initial));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(initial));
        Assert.Throws<InvalidOperationException>(() => valve.SolveHydraulic());

        solver.Solve(graph, Tight);

        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.InletFlow.Pressure, Is.EqualTo(forward ? High : Low));
        Assert.That(valve.OutletFlow.Pressure, Is.EqualTo(forward ? Low : High));
        Assert.That(graph.Nodes[0].Model!.CalcFlow.MassFlowRate, Is.Zero);
        Assert.That(graph.Nodes[1].Model!.CalcFlow.MassFlowRate, Is.Zero);
        Assert.That(solver.CheckResiduals(graph, Tight), Is.True);

        valve.Opening = 0.25;
        solver.Solve(graph, Tight);

        // The drop is the same, so the flow falls as the root of the resistance.
        var throttled = initial * Math.Sqrt(100 / valve.ResistanceCoefficient);
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(throttled).Within(1e-8));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(throttled).Within(1e-8));
        Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
    }

    [Test]
    public void ClosedFirstArcKeepsSecondFlow()
    {
        var reference = PressureGraph();
        var alone = new ValveModel(3, 0.2, 100);
        reference.AddArc(alone, 1, 2);
        Fill(reference);
        new HydraulicSolver().Solve(reference, Tight);
        var initial = alone.InletFlow.MassFlowRate;

        var (graph, first, second, loop) = ParallelGraph();
        var solver = new HydraulicSolver();
        solver.Solve(graph, Tight);

        Assert.That(second.InletFlow.MassFlowRate, Is.EqualTo(initial).Within(1e-8));
        Assert.That(second.OutletFlow.MassFlowRate, Is.EqualTo(initial).Within(1e-8));
        Assert.That(first.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(first.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(loop.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(loop.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(loop.InletFlow.Pressure, Is.EqualTo(Low));
        Assert.That(loop.OutletFlow.Pressure, Is.EqualTo(Low));
        Assert.That(graph.Nodes[0].Model!.CalcFlow.MassFlowRate, Is.EqualTo(initial).Within(1e-8));
        Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
    }

    [Test]
    public void ClosedResidualRejectsLeak()
    {
        var (graph, _, _, loop) = ParallelGraph();
        var solver = new HydraulicSolver();
        solver.Solve(graph, Tight);
        Assert.That(solver.CheckResiduals(graph, Tight), Is.True);

        // The leak is too small for the valve law to notice at these tolerances; only the closure detects it.
        const double leak = 1e-6;
        loop.InletFlow = loop.InletFlow with { MassFlowRate = leak };
        loop.OutletFlow = loop.OutletFlow with { MassFlowRate = leak };

        Assert.That(solver.CheckResiduals(graph, Tight), Is.False);
    }

    [Test]
    public void SteadyCutRequiresPressure()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Oil, 300));
        graph.AddNode(new JunctionModel(5));
        graph.AddNode(new JunctionModel(2));
        var valve = new ValveModel(3, 0.2, 100) { Opening = 0 };
        graph.AddArc(valve, 1, 5);
        graph.AddArc(new ValveModel(4, 0.2, 100), 5, 2);
        Fill(graph);

        Assert.That(() => new HydraulicSolver().Solve(graph, Tight),
            Throws.ArgumentException.With.Message.Contains("нет заданного давления").And.Message.Contains("узлы 2, 5"));
    }

    // A node cut off with a zero supply keeps the pressure of the last accepted layer, whatever happens at the source;
    // the opening drops the temporary reference and the node follows the source again.
    [Test]
    public void IsolatedNodeKeepsPressure()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, High, Oil, 300);
        graph.AddNode(source);
        graph.AddNode(new JunctionModel(2));
        var valve = new ValveModel(3, 0.2, 100);
        graph.AddArc(valve, 1, 2);
        Fill(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var node = graph.Nodes[1].Model!;
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var previous = node.CalcFlow.Pressure;

        valve.Opening = 0;
        source.SetBoundary(Low);
        for (var step = 0; step < 2; step++)
        {
            solver.Step(1, Tight);
            Assert.That(node.CalcFlow.Pressure, Is.EqualTo(previous));
            Assert.That(node.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
            Assert.That(node.CalcFlow.MassFlowRate, Is.Zero);
            Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
            Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);
            Assert.That(valve.InletFlow.Pressure, Is.EqualTo(Low));
            Assert.That(valve.OutletFlow.Pressure, Is.EqualTo(previous));
        }

        valve.Opening = 1;
        solver.Step(1, Tight);
        Assert.That(node.CalcFlow.Pressure, Is.Not.EqualTo(previous)); // reconnected
        Assert.That(node.CalcFlow.Pressure, Is.EqualTo(Low).Within(1e-3));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9));
    }

    // Nodes are added as 20, 10: the reference of the cut pump island is node 10, the lowest Id, not the first index.
    // The pump head still acts inside the island and moves the other node; a change of the supplies alone is checked
    // at every step.
    [Test]
    public void PumpIslandUsesLowestId()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, High, Oil, 300);
        graph.AddNode(source);
        var supply = ProducerModel.FromMassFlowRate(20, 10, Oil, 300);
        graph.AddNode(supply);
        var node10 = ConsumerModel.FromMassFlowRate(10, 10);
        graph.AddNode(node10);
        var valve = new ValveModel(3, 0.2, 100);
        var pump = new PumpModel(4, [200.0, -0.01, -2e-5]);
        graph.AddArc(valve, 1, 20);
        graph.AddArc(pump, 20, 10);
        Fill(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var previous10 = node10.CalcFlow.Pressure;
        var previous20 = supply.CalcFlow.Pressure;

        valve.Opening = 0;
        pump.RelativeFrequency = 0.9;
        solver.Step(1, Tight);

        Assert.That(node10.CalcFlow.Pressure, Is.EqualTo(previous10));
        Assert.That(node10.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
        Assert.That(node10.CalcFlow.MassFlowRate, Is.EqualTo(-10));
        Assert.That(supply.CalcFlow.MassFlowRate, Is.EqualTo(10));
        Assert.That(Math.Abs(pump.SolveHydraulic().Factor), Is.LessThanOrEqualTo(Tight.PressureAccuracy));
        Assert.That(pump.InletFlow.MassFlowRate, Is.EqualTo(10).Within(1e-9));
        Assert.That(supply.CalcFlow.Pressure, Is.GreaterThan(previous20), "the lower head raises the suction side");
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);

        // An incompatible supply without any switch rejects the step and keeps the accepted layer.
        var (time, accepted10, accepted20) = (solver.Time, node10.CalcFlow.Pressure, supply.CalcFlow.Pressure);
        supply.SetBoundary(11);
        Assert.That(() => solver.Step(1, Tight),
            Throws.ArgumentException.With.Message.Contains("кг/с").And.Message.Contains("10, 20"));
        Assert.That(solver.Time, Is.EqualTo(time));
        Assert.That(node10.CalcFlow.Pressure, Is.EqualTo(accepted10));
        Assert.That(supply.CalcFlow.Pressure, Is.EqualTo(accepted20));
        Assert.That(supply.CalcFlow.MassFlowRate, Is.EqualTo(10));

        supply.SetBoundary(10);
        source.SetBoundary(Low);
        valve.Opening = 1;
        solver.Step(1, Tight);
        Assert.That(node10.CalcFlow.Pressure, Is.Not.EqualTo(previous10)); // reconnected
        Assert.That(supply.CalcFlow.Pressure, Is.EqualTo(Low).Within(1e-3));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9));
        Assert.That(node10.CalcFlow.MassFlowRate, Is.EqualTo(-10));
    }

    // A rejected incompatible demand after a successful cut keeps the accepted layer and the command; the retry with the
    // restored demand matches a network that made only the successful steps.
    [Test]
    public void RetryAfterIslandImbalance()
    {
        var (graph, valve, consumer) = PumpIsland();
        var (control, controlValve, _) = PumpIsland();
        var solver = new DynamicSolver(new HydraulicSolver());
        var clean = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        clean.InitializeOnGeometryGrid(control);

        valve.Opening = controlValve.Opening = 0;
        solver.Step(1, Tight);
        clean.Step(1, Tight);
        Assert.That(DynamicSolverTests.Bits(graph, solver), Is.EqualTo(DynamicSolverTests.Bits(control, clean)));

        var before = DynamicSolverTests.Bits(graph, solver);
        consumer.SetBoundary(11);
        Assert.That(() => solver.Step(1, Tight), Throws.ArgumentException.With.Message.Contains("кг/с"));
        Assert.That(DynamicSolverTests.Bits(graph, solver), Is.EqualTo(before));
        Assert.That(valve.IsClosed, Is.True);

        consumer.SetBoundary(10);
        solver.Step(1, Tight);
        clean.Step(1, Tight);
        Assert.That(DynamicSolverTests.Bits(graph, solver), Is.EqualTo(DynamicSolverTests.Bits(control, clean)));
    }

    // Two cut nodes with +1 and −1 kg/s balance each other only through the source: every isolated group is checked on
    // its own, and the rejected step keeps the accepted layer and the command.
    [Test]
    public void OppositeIslandImbalancesFail()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Oil, 300));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 1, Oil, 300));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 1));
        var first = new ValveModel(4, 0.2, 100);
        var second = new ValveModel(5, 0.2, 100);
        graph.AddArc(first, 1, 2);
        graph.AddArc(second, 1, 3);
        Fill(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        solver.Step(1, Tight);
        var pressures = graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure).ToArray();
        var flows = (first.InletFlow.MassFlowRate, second.InletFlow.MassFlowRate);
        Assert.That(flows.Item1, Is.EqualTo(-1).Within(1e-9));
        Assert.That(flows.Item2, Is.EqualTo(1).Within(1e-9));

        (first.Opening, second.Opening) = (0, 0);
        Assert.That(() => solver.Step(1, Tight), Throws.ArgumentException.With.Message.Contains("кг/с"));

        Assert.That(solver.Time, Is.EqualTo(1));
        Assert.That(graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure), Is.EqualTo(pressures));
        Assert.That((first.InletFlow.MassFlowRate, second.InletFlow.MassFlowRate), Is.EqualTo(flows));
        Assert.That(first.IsClosed && second.IsClosed, Is.True);
    }

    // A temporary reference belongs only to a part cut off by a closed valve: a network that never had a given
    // pressure is rejected in dynamics as before.
    [Test]
    public void DynamicNetworkWithoutPressureFails()
    {
        var graph = new Graph();
        graph.AddNode(new JunctionModel(1));
        graph.AddNode(new JunctionModel(2));
        graph.AddArc(new ValveModel(3, 0.2, 100), 1, 2);
        Fill(graph);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);

        Assert.That(() => solver.Step(1, Tight), Throws.ArgumentException.With.Message.Contains("нет заданного давления"));
        Assert.That(solver.Time, Is.Zero);
    }

    // Parts joined only by closed valves need a given pressure somewhere among them: otherwise the network has none
    // and would fail only at the opening.
    [Test]
    public void ClosedValveBetweenUnsupportedPartsFails()
    {
        var graph = new Graph();
        graph.AddNode(new JunctionModel(1));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(5));
        graph.AddArc(new ValveModel(3, 0.2, 100) { Opening = 0 }, 1, 2);
        graph.AddArc(new ValveModel(4, 0.2, 100) { Opening = 0 }, 2, 5);
        Fill(graph);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);

        Assert.That(() => solver.Step(1, Tight),
            Throws.ArgumentException.With.Message.Contains("нет заданного давления").And.Message.Contains("узлы 1, 2, 5"));
        Assert.That(solver.Time, Is.Zero);
    }

    // A chain of cut parts is valid when one of them has a given pressure: each other part gets its own reference.
    [Test]
    public void ChainOfCutPartsWithOneSourceSteps()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Oil, 300));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(5));
        graph.AddArc(new ValveModel(3, 0.2, 100), 1, 2);
        var last = new ValveModel(4, 0.2, 100);
        graph.AddArc(last, 2, 5);
        Fill(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        ((ValveModel)graph.Arcs[0].Model!).Opening = 0;
        last.Opening = 0;

        solver.Step(1, Tight);

        Assert.That(solver.Time, Is.EqualTo(1));
        Assert.That(last.InletFlow.MassFlowRate, Is.Zero);
    }

    // The coupled steady run sees the closed valves through the hydraulics and carries no transport across them.
    [Test]
    public void StaticSolverWithClosedValves()
    {
        var (graph, first, second, loop) = ParallelGraph();
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties));
        var options = new StaticOptions();

        var result = solver.Solve(graph, options);

        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(first.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(first.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(loop.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(loop.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(second.InletFlow.MassFlowRate, Is.Positive);
        Assert.That(graph.Nodes[1].Model!.CalcFlow.MassFlowRate,
            Is.EqualTo(-second.OutletFlow.MassFlowRate).Within(1e-8));
        Assert.That(graph.Nodes[1].Model!.CalcFlow.Temperature, Is.EqualTo(300).Within(1e-6));
        Assert.That(hydraulic.CheckResiduals(graph, options.Hydraulic), Is.True);
        Assert.That(first.IsClosed && loop.IsClosed, Is.True);
    }

    // A closed valve cuts nothing when both its ends stay in one component: a closed loop or a closed valve parallel to
    // an open one leaves the network without a given pressure.
    [TestCase(1, 1)]
    [TestCase(1, 2)]
    public void ClosedValveInsideComponentGivesNoReference(long start, long end)
    {
        var graph = new Graph();
        graph.AddNode(new JunctionModel(1));
        graph.AddNode(new JunctionModel(2));
        graph.AddArc(new ValveModel(3, 0.2, 100), 1, 2);
        graph.AddArc(new ValveModel(4, 0.2, 100) { Opening = 0 }, start, end);
        Fill(graph);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);

        Assert.That(() => solver.Step(1, Tight),
            Throws.ArgumentException.With.Message.Contains("нет заданного давления").And.Message.Contains("узлы 1, 2"));
        Assert.That(solver.Time, Is.Zero);
    }

    /// <summary>
    /// Pressure source 1 — valve 3 — supply 20 (10 kg/s) — pump 4 — consumer 10 (10 kg/s); nodes are added as 20, 10.
    /// </summary>
    private static (Graph Graph, ValveModel Valve, ConsumerModel Consumer) PumpIsland()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Oil, 300));
        graph.AddNode(ProducerModel.FromMassFlowRate(20, 10, Oil, 300));
        var consumer = ConsumerModel.FromMassFlowRate(10, 10);
        graph.AddNode(consumer);
        var valve = new ValveModel(3, 0.2, 100);
        graph.AddArc(valve, 1, 20);
        graph.AddArc(new PumpModel(4, [200.0, -0.01, -2e-5]), 20, 10);
        Fill(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, valve, consumer);
    }

    /// <summary>Closed valve, open parallel valve and a closed loop at the low-pressure node, in this order.</summary>
    private static (Graph Graph, ValveModel First, ValveModel Second, ValveModel Loop) ParallelGraph()
    {
        var graph = PressureGraph();
        var first = new ValveModel(3, 0.2, 100) { Opening = 0 };
        var second = new ValveModel(4, 0.2, 100);
        var loop = new ValveModel(5, 0.2, 100) { Opening = 0 };
        graph.AddArc(first, 1, 2);
        graph.AddArc(second, 1, 2);
        graph.AddArc(loop, 2, 2);
        Fill(graph);
        return (graph, first, second, loop);
    }

    private static Graph PressureGraph()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, High, Oil, 300));
        graph.AddNode(ConsumerModel.FromPressure(2, Low));
        return graph;
    }

    private static Flow At(double pressure, double massFlow) => new Flow(pressure, massFlow, 300, Oil).Bind(Properties);

    private static void Fill(Graph graph)
    {
        foreach (var node in graph.Nodes)
        {
            var condition = node.Model!.Flow;
            node.Model.CalcFlow = At(condition.Pressure == 0 ? High : condition.Pressure, condition.MassFlowRate);
        }

        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            model.InletFlow = At(arc.Start.Model!.CalcFlow.Pressure, model.InletFlow.MassFlowRate);
            model.OutletFlow = At(arc.End.Model!.CalcFlow.Pressure, model.OutletFlow.MassFlowRate);
        }
    }
}
