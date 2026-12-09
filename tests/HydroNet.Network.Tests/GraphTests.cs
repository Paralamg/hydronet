using NUnit.Framework;

namespace HydroNet.Network.Tests;

[TestFixture]
public class GraphTests
{
    [Test]
    public void NewGraphIsEmpty()
    {
        var graph = new Graph();

        Assert.That(graph.Nodes, Is.Empty);
        Assert.That(graph.Arcs, Is.Empty);
    }

    [Test]
    public void AddNodePreservesIdentifierAndInsertionOrder()
    {
        var graph = new Graph();
        var nodes = graph.Nodes;
        var first = graph.AddNode(long.MaxValue);
        var second = graph.AddNode(-10);

        Assert.That(first.Id, Is.EqualTo(long.MaxValue));
        Assert.That(second.Id, Is.EqualTo(-10));
        Assert.That(nodes, Is.EqualTo(new[] { first, second }));
        Assert.That(graph.GetNode(first.Id), Is.SameAs(first));
        Assert.That(graph.TryGetNode(second.Id, out var found), Is.True);
        Assert.That(found, Is.SameAs(second));
    }

    [Test]
    public void AddArcPreservesEndpointsAndInsertionOrder()
    {
        var graph = new Graph();
        var start = graph.AddNode(20);
        var end = graph.AddNode(10);
        var arcs = graph.Arcs;
        var first = graph.AddArc(20, start.Id, end.Id);
        var second = graph.AddArc(4, start.Id, end.Id);

        Assert.That(first.Id, Is.EqualTo(20));
        Assert.That(first.Start, Is.SameAs(start));
        Assert.That(first.End, Is.SameAs(end));
        Assert.That(arcs, Is.EqualTo(new[] { first, second }));
        Assert.That(graph.GetArc(first.Id), Is.SameAs(first));
        Assert.That(graph.TryGetArc(second.Id, out var found), Is.True);
        Assert.That(found, Is.SameAs(second));
    }

    [Test]
    public void DuplicateIdentifiersAreRejected()
    {
        var graph = new Graph();
        var node = graph.AddNode(1);
        var arc = graph.AddArc(1, 1, 1);

        Assert.That(() => graph.AddNode(1), Throws.TypeOf<ArgumentException>());
        Assert.That(() => graph.AddArc(1, 1, 1), Throws.TypeOf<ArgumentException>());
        Assert.That(graph.Nodes, Is.EqualTo(new[] { node }));
        Assert.That(graph.Arcs, Is.EqualTo(new[] { arc }));
    }

    [TestCase(99, 1)]
    [TestCase(1, 99)]
    public void AddArcRequiresBothEndpoints(long startNodeId, long endNodeId)
    {
        var graph = new Graph();
        graph.AddNode(1);

        Assert.That(() => graph.AddArc(1, startNodeId, endNodeId), Throws.TypeOf<KeyNotFoundException>());
        Assert.That(graph.Arcs, Is.Empty);
    }

    [Test]
    public void LookupsReportMissingIdentifiers()
    {
        var graph = new Graph();

        Assert.That(() => graph.GetNode(1), Throws.TypeOf<KeyNotFoundException>());
        Assert.That(() => graph.GetArc(1), Throws.TypeOf<KeyNotFoundException>());
        Assert.That(graph.TryGetNode(1, out var node), Is.False);
        Assert.That(node, Is.Null);
        Assert.That(graph.TryGetArc(1, out var arc), Is.False);
        Assert.That(arc, Is.Null);
    }

    [Test]
    public void IncidentArcQueriesRespectDirectionAndIncludeLoops()
    {
        var graph = new Graph();
        graph.AddNode(1);
        graph.AddNode(2);
        graph.AddNode(3);
        var incoming = graph.AddArc(30, 2, 1);
        var outgoing = graph.AddArc(20, 1, 2);
        var loop = graph.AddArc(10, 1, 1);
        var parallel = graph.AddArc(5, 2, 1);
        graph.AddArc(1, 2, 2);

        Assert.That(graph.GetIncomingArcs(1), Is.EqualTo(new[] { incoming, loop, parallel }));
        Assert.That(graph.GetOutgoingArcs(1), Is.EqualTo(new[] { outgoing, loop }));
        Assert.That(graph.GetIncomingArcs(3), Is.Empty);
        Assert.That(graph.GetOutgoingArcs(3), Is.Empty);
        Assert.That(() => graph.GetIncomingArcs(99), Throws.TypeOf<KeyNotFoundException>());
        Assert.That(() => graph.GetOutgoingArcs(99), Throws.TypeOf<KeyNotFoundException>());
    }

    [Test]
    public void RemoveArcKeepsItsEndpointsAndOtherArcs()
    {
        var graph = new Graph();
        var start = graph.AddNode(1);
        var end = graph.AddNode(2);
        graph.AddArc(10, 1, 2);
        var retained = graph.AddArc(20, 1, 2);

        Assert.That(graph.RemoveArc(10), Is.True);
        Assert.That(graph.RemoveArc(10), Is.False);
        Assert.That(graph.TryGetArc(10, out _), Is.False);
        Assert.That(graph.Arcs, Is.EqualTo(new[] { retained }));
        Assert.That(graph.Nodes, Is.EqualTo(new[] { start, end }));
    }

    [Test]
    public void RemoveNodeRemovesOnlyItsIncidentArcs()
    {
        var graph = new Graph();
        var first = graph.AddNode(30);
        graph.AddNode(1);
        var last = graph.AddNode(20);
        graph.AddArc(10, 30, 1);
        graph.AddArc(11, 1, 20);
        graph.AddArc(12, 1, 1);
        var retained = graph.AddArc(13, 30, 20);

        Assert.That(graph.RemoveNode(1), Is.True);
        Assert.That(graph.RemoveNode(1), Is.False);
        Assert.That(graph.TryGetNode(1, out _), Is.False);
        Assert.That(graph.Nodes, Is.EqualTo(new[] { first, last }));
        Assert.That(graph.Arcs, Is.EqualTo(new[] { retained }));
        Assert.That(graph.TryGetArc(10, out _), Is.False);
        Assert.That(graph.TryGetArc(11, out _), Is.False);
        Assert.That(graph.TryGetArc(12, out _), Is.False);
    }
}
