using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Dynamic;

public class StepAllocationTests
{
    // SaveLayer of the only wave pipe copies its batch queue once per user step.
    private const long BatchQueueCopy = 248;

    [TestCase(1)]
    [TestCase(20)]
    public void RepeatedStepWithoutSparseBlocksAllocatesOnlyBatchQueueCopy(int valves)
    {
        var (graph, _) = Star(valves);
        var hydraulic = new HydraulicSolver();
        hydraulic.Diagnostics.Enabled = true;
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        Step(3);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Step(10);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(hydraulic.Diagnostics.LargestBlock, Is.LessThanOrEqualTo(1));
        Assert.That(allocated, Is.EqualTo(10 * BatchQueueCopy));

        void Step(int count)
        {
            for (var i = 0; i < count; i++)
                solver.Step(1, DynamicSolverTests.Tight);
        }
    }

    [Test]
    public void FailedStepAfterSuccessfulOnesRestoresArcs()
    {
        var (graph, pump) = Star(2);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        for (var i = 0; i < 3; i++)
            solver.Step(1, DynamicSolverTests.Tight);
        var before = graph.Arcs.Select(arc => (arc.Model!.InletFlow, arc.Model.OutletFlow)).ToArray();

        pump.RelativeFrequency = 0.5;
        Assert.Throws<InvalidOperationException>(() =>
            solver.Step(1, new HydraulicOptions { PressureAccuracy = 1e-6, MaxIterations = 1 }));

        var after = graph.Arcs.Select(arc => (arc.Model!.InletFlow, arc.Model.OutletFlow)).ToArray();
        Assert.That(after, Is.EqualTo(before));
        for (var i = 0; i < after.Length; i++)
        {
            Assert.That(after[i].InletFlow.PropertiesModel, Is.SameAs(before[i].InletFlow.PropertiesModel));
            Assert.That(after[i].OutletFlow.PropertiesModel, Is.SameAs(before[i].OutletFlow.PropertiesModel));
        }
    }

    // DynamicSolver restores the arcs from its own snapshot as well, which would hide a broken rollback buffer.
    [Test]
    public void FailedHydraulicSolveRestoresArcsFromReusedBuffer()
    {
        var (graph, pump) = Star(2);
        var hydraulic = new HydraulicSolver();
        var setup = DynamicSetup.Build(graph, new WaveOptions { MaxSegmentLength = 1000 }, hydraulic,
            waveSpeed => WaveTimeStep.Choose(waveSpeed, 1000).TimeStep);
        for (var i = 0; i < 3; i++)
        {
            // Every accepted step changes the arcs, so a buffer left from an earlier step differs.
            pump.RelativeFrequency = 1 - 0.05 * i;
            Solve(DynamicSolverTests.Tight);
            foreach (var port in setup.Ports)
                port.CompleteStep();
            setup.Network.WriteResults();
        }
        var before = States();

        pump.RelativeFrequency = 0.5;
        Assert.Throws<InvalidOperationException>(() =>
            Solve(new HydraulicOptions { PressureAccuracy = 1e-6, MaxIterations = 1 }));

        Assert.That(States(), Is.EqualTo(before));

        void Solve(HydraulicOptions options)
        {
            setup.Preparation.BeginStep(setup.TimeStep, default);
            hydraulic.Solve(setup.Network, options, default, dynamicStep: true);
        }

        (Flow, Flow)[] States() => [.. graph.Arcs.Select(arc => (arc.Model!.InletFlow, arc.Model.OutletFlow))];
    }

    /// <summary>
    /// Producer at 5 MPa feeding separate consumers of 100 kg/s through a wave pipe of 10 km, a pump and valves: every
    /// free node forms its own block.
    /// </summary>
    private static (Graph Graph, PumpModel Pump) Star(int valves)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, DynamicSolverTests.Pin, DynamicSolverTests.Mix,
            DynamicSolverTests.Temperature));
        for (var i = 0; i < valves + 2; i++)
            graph.AddNode(ConsumerModel.FromMassFlowRate(2 + i, 100));
        graph.AddArc(DynamicSolverTests.WavePipe(100, DynamicSolverTests.Horizontal(10_000, 1000)), 1, 2);
        var pump = new PumpModel(101, [200.0, -0.01, -2e-5]);
        graph.AddArc(pump, 1, 3);
        for (var i = 0; i < valves; i++)
            graph.AddArc(new ValveModel(102 + i, DynamicSolverTests.Diameter, 3), 1, 4 + i);
        DynamicSolverTests.Bind(graph);
        new HydraulicSolver().Solve(graph, DynamicSolverTests.Tight);
        return (graph, pump);
    }
}
