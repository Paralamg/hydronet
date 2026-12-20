using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models;
using HydroNet.Network;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests;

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

        valve.IsClosed = true;
        valve.ResistanceCoefficient = 400;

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

        valve.IsClosed = false;
        solver.Solve(graph, Tight);

        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(initial / 2).Within(1e-8));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(initial / 2).Within(1e-8));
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
        graph.AddNode(new NodeModel(2));
        var valve = new ValveModel(3, 0.2, 100) { IsClosed = true };
        graph.AddArc(valve, 1, 2);
        Fill(graph);

        Assert.Throws<ArgumentException>(() => new HydraulicSolver().Solve(graph, Tight));
    }

    /// <summary>Closed valve, open parallel valve and a closed loop at the low-pressure node, in this order.</summary>
    private static (Graph Graph, ValveModel First, ValveModel Second, ValveModel Loop) ParallelGraph()
    {
        var graph = PressureGraph();
        var first = new ValveModel(3, 0.2, 100) { IsClosed = true };
        var second = new ValveModel(4, 0.2, 100);
        var loop = new ValveModel(5, 0.2, 100) { IsClosed = true };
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
