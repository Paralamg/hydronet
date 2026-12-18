using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models;
using HydroNet.Network;
using HydroNet.Solvers.Network;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests;

public class ComputationalNetworkTests
{
    private const double Pin = 1e6;
    private static readonly OilPassport Oil = new(1, 1, 850, Pin, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Oil]);
    private static readonly OilMixture Mix = new([(Oil, 1)]);

    [Test]
    public void SegmentsBecomeInternalNodes()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, Pin, Mix, 300);
        var junction = ConsumerModel.FromMassFlowRate(2, 0);
        var sink = ConsumerModel.FromPressure(3, Pin);
        graph.AddNode(source);
        graph.AddNode(junction);
        graph.AddNode(sink);
        var pipe = new PipeModel(10, new PipeGeometry(300, 0.1, 0, 100,
            [new ElevationPoint(0, 0), new ElevationPoint(300, 0)]));
        var pump = new PumpModel(20, [100, -1]);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(pump, 2, 3);
        source.CalcFlow = source.Flow;
        junction.CalcFlow = new Flow(Pin - 3000, 0);
        sink.CalcFlow = sink.Flow;
        pipe.InletFlow = new Flow(Pin, 4);

        var network = ComputationalNetwork.BuildSteady(graph);

        Assert.That(network.Graph, Is.SameAs(graph));
        Assert.That(network.NodeCount, Is.EqualTo(5));
        for (var i = 0; i < 3; i++)
            Assert.That(network.GraphNode(i), Is.SameAs(graph.Nodes[i]));
        Assert.That(network.GraphNode(3), Is.Null);
        Assert.That(network.GraphNode(4), Is.Null);
        Assert.That(network.IsPressureKnown(0) && !network.IsPressureKnown(1) && network.IsPressureKnown(2));
        Assert.That(network.IsPressureKnown(3) || network.IsPressureKnown(4), Is.False);
        Assert.That(network.Pressure(3), Is.EqualTo(Pin - 1000).Within(1e-9));
        Assert.That(network.Pressure(4), Is.EqualTo(Pin - 2000).Within(1e-9));
        Assert.That(network.ExternalFlow(3), Is.Zero);

        Assert.That(network.Branches, Has.Count.EqualTo(4));
        Assert.That(network.Branches.Select(b => (b.Start, b.End)),
            Is.EqualTo(new[] { (0, 3), (3, 4), (4, 1), (1, 2) }));
        Assert.That(network.Branches.Select(b => b.ArcId), Is.EqualTo(new long[] { 10, 10, 10, 20 }));
        Assert.That(network.Branches.Take(3), Is.All.InstanceOf<SegmentBranch>());
        Assert.That(network.Branches[3], Is.InstanceOf<ModelBranch>());
        Assert.That(Enumerable.Range(0, 3).Select(network.BranchFlow), Is.All.EqualTo(4));
        Assert.That(network.GraphNodeIndex(graph.Nodes[2]), Is.EqualTo(2));
    }

    [Test]
    public void LinearBranchToPressureNode()
    {
        const double g = 3, resistance = 250, boundary = 2e5;
        var graph = new Graph();
        var supply = ProducerModel.FromMassFlowRate(1, g, Mix, 300, Pin);
        graph.AddNode(supply);
        supply.CalcFlow = supply.Flow;
        var network = ComputationalNetwork.Create(graph);
        var fixedNode = network.AddPressureNode(boundary);
        network.AddBranch(new LinearBranch(0, fixedNode, 99, resistance));

        new HydraulicSolver().Solve(network, new HydraulicOptions { MaxIterations = 1 }, CancellationToken.None);

        Assert.That(network.Pressure(0), Is.EqualTo(boundary + resistance * g).Within(1e-6));
        Assert.That(network.BranchFlow(0), Is.EqualTo(g).Within(1e-9));
        Assert.That(network.ExternalFlow(fixedNode), Is.EqualTo(-g).Within(1e-9));
        Assert.That(supply.CalcFlow.Pressure, Is.EqualTo(Pin));

        network.WriteResults();

        Assert.That(supply.CalcFlow.Pressure, Is.EqualTo(boundary + resistance * g).Within(1e-6));
        Assert.That(supply.CalcFlow.MassFlowRate, Is.EqualTo(g));
        Assert.That(graph.Nodes, Has.Count.EqualTo(1));
        Assert.That(graph.Arcs, Is.Empty);
    }

    [Test]
    public void GraphUnchangedAfterSolve()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, Pin, Mix, 300);
        var junction = ConsumerModel.FromMassFlowRate(2, 0);
        var sink = ConsumerModel.FromMassFlowRate(3, 2);
        graph.AddNode(source);
        graph.AddNode(junction);
        graph.AddNode(sink);
        var first = new PipeModel(10, new PipeGeometry(300, 0.1, 0, 100,
            [new ElevationPoint(0, 0), new ElevationPoint(300, 5)]));
        var second = new PipeModel(20, new PipeGeometry(400, 0.1, 0, 100,
            [new ElevationPoint(0, 5), new ElevationPoint(400, 0)]));
        graph.AddArc(first, 1, 2);
        graph.AddArc(second, 2, 3);
        foreach (var node in graph.Nodes)
            node.Model!.CalcFlow = new Flow(Pin, node.Model.Flow.MassFlowRate, 300, Mix).Bind(Properties);
        foreach (var pipe in new[] { first, second })
            pipe.InletFlow = pipe.OutletFlow = new Flow(Pin, 0, 300, Mix).Bind(Properties);
        var nodes = graph.Nodes.ToArray();
        var arcs = graph.Arcs.Select(a => (a, a.Id, a.Start, a.End, a.Model)).ToArray();

        new HydraulicSolver().Solve(graph);

        Assert.That(graph.Nodes, Is.EqualTo(nodes));
        Assert.That(graph.Nodes.Select(n => n.Id), Is.EqualTo(new long[] { 1, 2, 3 }));
        Assert.That(graph.Arcs.Select(a => (a, a.Id, a.Start, a.End, a.Model)), Is.EqualTo(arcs));
        Assert.That(first.HasProfile && second.HasProfile);
        Assert.That(second.Pressures[^1], Is.EqualTo(sink.CalcFlow.Pressure));
    }
}
