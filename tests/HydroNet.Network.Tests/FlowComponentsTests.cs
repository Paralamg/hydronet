using NUnit.Framework;

namespace HydroNet.Network.Tests;

[TestFixture]
public class FlowComponentsTests
{
    [Test]
    public void LoopAndParallelEdges()
    {
        var graph = new Graph();
        graph.AddNode(40);
        graph.AddNode(20);
        graph.AddNode(30);
        graph.AddNode(10);
        graph.AddArc(90, 40, 20);
        graph.AddArc(20, 20, 30);
        graph.AddArc(50, 30, 20);
        graph.AddArc(10, 30, 10);
        graph.AddArc(30, 40, 20);
        graph.AddArc(40, 10, 10);
        graph.AddArc(60, 10, 40);

        var order = FlowComponents.Order(graph, [1, 1, 1, 1, 1, 1, 0]);

        Assert.That(order.Select(component => component.Length), Is.EqualTo(new[] { 1, 2, 1 }));
        Assert.That(order[0], Is.EqualTo(new[] { 0 }));
        Assert.That(order[1], Is.EquivalentTo(new[] { 1, 2 }));
        Assert.That(order[2], Is.EqualTo(new[] { 3 }));
    }

    [Test]
    public void LongChain()
    {
        const int nodeCount = 100_000;
        var graph = new Graph();
        var signs = new int[nodeCount - 1];
        graph.AddNode(0);
        for (int i = 1; i < nodeCount; i++)
        {
            graph.AddNode(i);
            graph.AddArc(i, i - 1, i);
            signs[i - 1] = 1;
        }

        var order = FlowComponents.Order(graph, signs);

        Assert.That(order.Select(component => component.Single()), Is.EqualTo(Enumerable.Range(0, nodeCount)));
    }

    [Test]
    public void IsolatedNodeRemainsInOrder()
    {
        var graph = new Graph();
        graph.AddNode(10);
        graph.AddNode(20);
        graph.AddNode(30);
        graph.AddArc(100, 10, 30);

        var order = FlowComponents.Order(graph, [1]);
        var indices = order.Select(component => component.Single()).ToList();

        Assert.That(indices, Is.EquivalentTo(new[] { 0, 1, 2 }));
        Assert.That(indices.IndexOf(0), Is.LessThan(indices.IndexOf(2)));
    }

    [Test]
    public void ReversedSignChangesOrderWithoutChangingArc()
    {
        var graph = new Graph();
        var start = graph.AddNode(10);
        var end = graph.AddNode(20);
        var arc = graph.AddArc(30, start.Id, end.Id);

        var forward = FlowComponents.Order(graph, [1]);
        var reverse = FlowComponents.Order(graph, [-1]);

        Assert.That(forward.Select(component => component.Single()), Is.EqualTo(new[] { 0, 1 }));
        Assert.That(reverse.Select(component => component.Single()), Is.EqualTo(new[] { 1, 0 }));
        Assert.That(graph.Arcs.Single(), Is.SameAs(arc));
        Assert.That(arc.Start, Is.SameAs(start));
        Assert.That(arc.End, Is.SameAs(end));
    }

    [Test]
    public void RejectsWrongSignCount()
    {
        var graph = new Graph();
        graph.AddNode(10);
        graph.AddArc(20, 10, 10);

        Assert.That(() => FlowComponents.Order(graph, []), Throws.InstanceOf<ArgumentException>());
    }

    [TestCase(-2)]
    [TestCase(2)]
    public void RejectsInvalidSign(int sign)
    {
        var graph = new Graph();
        graph.AddNode(10);
        graph.AddArc(20, 10, 10);

        Assert.That(() => FlowComponents.Order(graph, [sign]), Throws.InstanceOf<ArgumentException>());
    }
}
