using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using NUnit.Framework;

namespace HydroNet.Network.Tests;

public class GraphModelTests
{
    [Test]
    public void AddWithModelsPreservesReferencesAndArcDirection()
    {
        var graph = new Graph();
        var inletModel = new NodeModel(20);
        var outletModel = new NodeModel(10);
        var pipeModel = new ArcModel(5);

        var inlet = graph.AddNode(inletModel);
        var outlet = graph.AddNode(outletModel);
        var pipe = graph.AddArc(pipeModel, inlet.Id, outlet.Id);

        inletModel.CalcFlow = new Flow(500_000, 0.1);

        Assert.That(graph.GetNode(20).Model, Is.SameAs(inletModel));
        Assert.That(graph.GetNode(10).Model, Is.SameAs(outletModel));
        Assert.That(graph.GetArc(5).Model, Is.SameAs(pipeModel));
        Assert.That(pipe.Start.Model!.CalcFlow, Is.EqualTo(new Flow(500_000, 0.1)));
        Assert.That(pipe.End, Is.SameAs(outlet));

        var incidence = graph.BuildIncidenceMatrix();
        Assert.That(incidence[0, 0], Is.EqualTo(-1));
        Assert.That(incidence[1, 0], Is.EqualTo(1));
    }

    [Test]
    public void ModelsUseTheSameIdentifierRulesAsTopology()
    {
        var graph = new Graph();
        var node = graph.AddNode(1);
        var arc = graph.AddArc(2, 1, 1);

        Assert.That(node.Model, Is.Null);
        Assert.That(arc.Model, Is.Null);
        Assert.That(() => graph.AddNode(new NodeModel(1)), Throws.TypeOf<ArgumentException>());
        Assert.That(() => graph.AddArc(new ArcModel(2), 1, 1), Throws.TypeOf<ArgumentException>());
        Assert.That(() => graph.AddArc(new ArcModel(3), 1, 99), Throws.TypeOf<KeyNotFoundException>());
        Assert.That(graph.Nodes, Is.EqualTo(new[] { node }));
        Assert.That(graph.Arcs, Is.EqualTo(new[] { arc }));
    }

    private sealed class NodeModel(long id) : INodeModel
    {
        public long Id { get; } = id;

        public bool IsProducer => false;
        public NodeBorderType BorderType => NodeBorderType.Pressure;

        public Flow Flow { get; } = new(500_000, 0);

        public Flow CalcFlow { get; set; }
    }

    private sealed class ArcModel(long id) : IArcModel
    {
        public long Id { get; } = id;

        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public Flow InletFlow { get; set; }

        public Flow OutletFlow { get; set; }
    }
}
