using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class HydraulicDiagnosticsTests
{
    [Test]
    public void DisabledByDefaultAndCountsNothing()
    {
        var solver = new HydraulicSolver();
        Assert.That(solver.Diagnostics.Enabled, Is.False);

        solver.Solve(ValveChain(), Tight);

        var diagnostics = solver.Diagnostics;
        Assert.That(new[]
        {
            diagnostics.Solves, diagnostics.Iterations, diagnostics.LinearSolves, diagnostics.StructureBuilds,
            diagnostics.EvaluateTicks, diagnostics.LinearizeTicks, diagnostics.AssembleTicks, diagnostics.LuTicks,
            diagnostics.CorrectTicks, diagnostics.StructureTicks
        }, Is.All.Zero);
    }

    [Test]
    public void EnabledCountsIterationsAndStages()
    {
        var solver = new HydraulicSolver();
        solver.Diagnostics.Enabled = true;

        solver.Solve(ValveChain(), Tight);

        var diagnostics = solver.Diagnostics;
        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.Solves, Is.EqualTo(1));
            Assert.That(diagnostics.Iterations, Is.GreaterThanOrEqualTo(1));
            // The first solve after a rebuild counts as structure time, so LuTicks needs at least two.
            Assert.That(diagnostics.LinearSolves, Is.InRange(2, diagnostics.Iterations));
            Assert.That(diagnostics.StructureBuilds, Is.EqualTo(1));
            Assert.That(diagnostics.EvaluateTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(diagnostics.LinearizeTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(diagnostics.AssembleTicks, Is.Positive);
            Assert.That(diagnostics.LuTicks, Is.Positive);
            Assert.That(diagnostics.CorrectTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(diagnostics.StructureTicks, Is.Positive);
            Assert.That(diagnostics.BlockCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(diagnostics.LargestBlock, Is.GreaterThanOrEqualTo(1));
            // Three free nodes in a chain: a tridiagonal matrix.
            Assert.That(diagnostics.NonZeros, Is.EqualTo(7));
        });

        diagnostics.Reset();

        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.Enabled, Is.True);
            Assert.That(diagnostics.Solves + diagnostics.Iterations + diagnostics.LinearSolves +
                        diagnostics.StructureBuilds, Is.Zero);
            Assert.That(diagnostics.EvaluateTicks + diagnostics.LinearizeTicks + diagnostics.AssembleTicks +
                        diagnostics.LuTicks + diagnostics.CorrectTicks + diagnostics.StructureTicks, Is.Zero);
            Assert.That(diagnostics.NonZeros, Is.EqualTo(7), "the structure is still the last built one");
        });
    }

    [Test]
    public void FirstLinearSolveAfterRebuildCountsAsStructure()
    {
        var solver = new HydraulicSolver();
        solver.Diagnostics.Enabled = true;
        // Loose tolerances accept the first correction, so there is exactly one linear solve.
        var loose = new HydraulicOptions { PressureAccuracy = 1e12, FlowRateAccuracy = 1e12 };

        solver.Solve(ValveChain(), loose);

        Assert.Multiple(() =>
        {
            Assert.That(solver.Diagnostics.LinearSolves, Is.EqualTo(1));
            Assert.That(solver.Diagnostics.LuTicks, Is.Zero);
            Assert.That(solver.Diagnostics.StructureTicks, Is.Positive);
        });
    }

    [Test]
    public void RepeatedSolveWithoutRebuildCountsAsLu()
    {
        var graph = ValveChain();
        var network = ComputationalNetwork.BuildSteady(graph);
        var solver = new HydraulicSolver();
        solver.Diagnostics.Enabled = true;
        solver.Solve(network, Tight, CancellationToken.None);
        var diagnostics = solver.Diagnostics;
        var (lu, structure, builds, linear) = (diagnostics.LuTicks, diagnostics.StructureTicks,
            diagnostics.StructureBuilds, diagnostics.LinearSolves);
        // A changed resistance makes the converged state unbalanced again.
        ((LocalResistanceModel)graph.Arcs.First().Model!).ResistanceCoefficient = 40;

        solver.Solve(network, Tight, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(diagnostics.LinearSolves, Is.GreaterThan(linear));
            Assert.That(diagnostics.LuTicks, Is.GreaterThan(lu));
            Assert.That(diagnostics.StructureTicks, Is.EqualTo(structure));
            Assert.That(diagnostics.StructureBuilds, Is.EqualTo(builds));
        });
    }

    [Test]
    public void DynamicStepIsBitwiseIdenticalWithDiagnostics()
    {
        var (plain, plainConsumer) = WaveLine();
        var (measured, measuredConsumer) = WaveLine();
        var hydraulic = new HydraulicSolver();
        hydraulic.Diagnostics.Enabled = true;
        var first = new DynamicSolver(new HydraulicSolver());
        var second = new DynamicSolver(hydraulic);
        first.Initialize(plain, new WaveOptions { MaxSegmentLength = 500 });
        second.Initialize(measured, new WaveOptions { MaxSegmentLength = 500 });
        plainConsumer.SetBoundary(390);
        measuredConsumer.SetBoundary(390);

        for (var step = 0; step < 5; step++)
        {
            first.Step(1, Tight);
            second.Step(1, Tight);
            Assert.That(Bits(measured, second), Is.EqualTo(Bits(plain, first)), $"step {step}");
        }

        Assert.That(hydraulic.Diagnostics.Iterations, Is.Positive);
    }

    /// <summary>Producer — three valves in series — consumer.</summary>
    private static Graph ValveChain()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(ConsumerModel.FromMassFlowRate(4, 100));
        for (var i = 1; i <= 3; i++)
            graph.AddArc(new LocalResistanceModel(10 + i, Diameter, 10), i, i + 1);
        Bind(graph);
        return graph;
    }

    /// <summary>Producer — wave pipe 10 km — junction — pump — consumer.</summary>
    private static (Graph Graph, ConsumerModel Consumer) WaveLine()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, Horizontal(10_000, 1000)), 1, 2);
        graph.AddArc(new PumpModel(20, [200.0, -0.01, -2e-5]), 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, consumer);
    }
}
