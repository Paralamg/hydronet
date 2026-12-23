using HydroNet.Abstractions.Models;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class SolutionPressureTests
{
    [Test]
    public void UnreachableRegimeReportsSolutionPressureAndKeepsGraph()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 100));
        // The static head of 700 m of oil exceeds the supply pressure.
        graph.AddArc(new PipeModel(3, 1000, Diameter, Roughness, 700), 1, 2);
        Bind(graph);
        var before = States(graph);

        var error = Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That(error!.Message, Does.StartWith("Решение даёт недопустимое давление"));
        Assert.That(States(graph), Is.EqualTo(before));
    }

    // The loss of the pipe is comparable with the bulk modulus of the oil, so a density derivative left over below the
    // property floor would keep Newton from converging and hide the real reason behind the iteration limit.
    [TestCase(0.1, 200)]
    [TestCase(0.1, 2000)]
    [TestCase(0.7, 50_000)]
    [TestCase(0.7, 200_000)]
    public void GrosslyUnreachableRegimeReportsSolutionPressure(double diameter, double demand)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, demand));
        graph.AddArc(new PipeModel(3, 50_000, diameter, Roughness, 0), 1, 2);
        Bind(graph);
        var before = States(graph);

        var error = Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That(error!.Message, Does.StartWith("Решение даёт недопустимое давление"));
        Assert.That(States(graph), Is.EqualTo(before));
    }

    [Test]
    public void RejectedDynamicStepKeepsAcceptedState()
    {
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, Horizontal(10_000, 1000)), 1, 2);
        graph.AddArc(WavePipe(11, Horizontal(10_000, 1000)), 2, 3);
        Bind(graph);
        var options = new HydraulicOptions();
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, options);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });
        solver.Step(1, options);
        var (time, before) = (solver.Time, States(graph));

        consumer.SetBoundary(1e6);
        var error = Assert.Throws<InvalidOperationException>(() => solver.Step(1, options));

        Assert.That(error!.Message, Does.StartWith("Решение даёт недопустимое давление"));
        Assert.That(solver.Time, Is.EqualTo(time));
        Assert.That(States(graph), Is.EqualTo(before));
    }

    private static Flow[] States(Graph graph) =>
        [.. graph.Nodes.Select(n => n.Model!.CalcFlow),
         .. graph.Arcs.SelectMany(a => new[] { a.Model!.InletFlow, a.Model.OutletFlow })];
}
