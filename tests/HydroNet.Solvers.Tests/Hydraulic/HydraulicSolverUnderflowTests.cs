using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class HydraulicSolverUnderflowTests
{
    // The flow in a ring without demand falls below the range of normal doubles while the rest still converges.
    [TestCase(4.80e6, 55, 55)]
    [TestCase(4.81e6, 10, 15)]
    [TestCase(4.81e6, 20, 30)]
    public void IdleRingDoesNotRejectSolution(double source, double first, double second)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, source, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromPressure(2, 4.7e6));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(new JunctionModel(4));
        var feeding = new LocalResistanceModel(100, 0.2, 78);
        graph.AddArc(feeding, 1, 2);
        graph.AddArc(new LocalResistanceModel(101, 0.2, 15), 3, 1);
        graph.AddArc(new LocalResistanceModel(102, 0.2, first), 4, 3);
        graph.AddArc(new LocalResistanceModel(104, 0.2, second), 4, 3);
        Bind(graph);

        new HydraulicSolver().Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-10 });

        Assert.That(feeding.InletFlow.MassFlowRate, Is.Positive);
        foreach (var arc in graph.Arcs.Skip(1))
            Assert.That(arc.Model!.InletFlow.MassFlowRate, Is.Zero.Within(1e-10));
    }
}
