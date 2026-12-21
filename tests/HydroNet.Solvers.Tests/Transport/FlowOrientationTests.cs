using HydroNet.Abstractions.Models;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Transport;

public class FlowOrientationTests
{
    [Test]
    public void ReverseAndRejectLostMass()
    {
        var graph = new Graph();
        var source = new Boundary(91, 2);
        var sink = new Boundary(82, -2);
        var start = graph.AddNode(source);
        var end = graph.AddNode(sink);
        var pipe = CreatePipe(73, 2);
        var arc = graph.AddArc(pipe, start.Id, end.Id);
        var forward = FlowOrientation.Build(graph, new());

        source.CalcFlow = new Flow(0, -2);
        sink.CalcFlow = new Flow(0, 2);
        pipe.InletFlow = pipe.OutletFlow = new Flow(0, -2);
        var reverse = FlowOrientation.Build(graph, new());

        Assert.That(reverse.Graph, Is.SameAs(graph));
        Assert.That(forward.Signs[0], Is.EqualTo(1));
        Assert.That(reverse.Signs[0], Is.EqualTo(-1));
        Assert.That(reverse.Incoming[0], Is.EqualTo(new[] { 0 }));
        Assert.That(reverse.Outgoing[1], Is.EqualTo(new[] { 0 }));
        Assert.That(reverse.Components.SelectMany(nodes => nodes), Is.EqualTo(new[] { 1, 0 }));
        Assert.That(reverse.ExternalFlows, Is.EqualTo(new[] { -2.0, 2.0 }));
        Assert.That(arc.Start, Is.SameAs(start));
        Assert.That(arc.End, Is.SameAs(end));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(-2));

        var split = new Graph();
        split.AddNode(new Boundary(1, 1.5e-8));
        split.AddNode(new Boundary(2, -0.75e-8));
        split.AddNode(new Boundary(3, -0.75e-8));
        split.AddArc(CreatePipe(1, 0.75e-8), 1, 2);
        split.AddArc(CreatePipe(2, 0.75e-8), 1, 3);

        Assert.That(FlowOrientation.Build(split, new()).Signs, Is.EqualTo(new[] { 1, 1 }));
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.Build(split, new(1e-8, 1e-8)));
    }

    [Test]
    public void IncludesExternalFlowInDiscardedMass()
    {
        var graph = CreateLine(1.5e-8, -1.5e-8, 1.5e-8);

        Assert.That(() => FlowOrientation.Build(graph, new(2e-8, 1e-8)),
            Throws.InvalidOperationException.With.Message.Contains("исключённый расход узла 1"));
        var stopped = FlowOrientation.Build(graph, new(2e-8, 2e-8));
        Assert.That(stopped.Signs, Is.EqualTo(new[] { 0 }));
        Assert.That(stopped.ExternalFlows, Is.All.Zero);
        Assert.That(stopped.Incoming[1], Is.Empty);
    }

    [Test]
    public void AcceptsDiscardedNoiseLoopWhoseThroughputIsBelowTolerance()
    {
        // Each counterflow both enters and leaves the node, so it is counted once as throughput.
        const double mass = 0.75e-8;
        var graph = CreateLine(0, 0, mass);
        graph.AddArc(CreatePipe(44, -mass), 1, 2);

        Assert.That(FlowOrientation.Build(graph, new(1e-8, 1e-8)).Signs, Is.All.Zero);
    }

    [Test]
    public void RejectsManyDiscardedCounterflowsEvenWhenNodeBalancesAreZero()
    {
        const double mass = 0.6e-8;
        var graph = CreateLine(0, 0, mass);
        graph.AddArc(CreatePipe(44, mass), 1, 2);
        graph.AddArc(CreatePipe(45, -mass), 1, 2);
        graph.AddArc(CreatePipe(46, -mass), 1, 2);

        Assert.That(() => FlowOrientation.Build(graph, new(1e-8, 1e-8)),
            Throws.InvalidOperationException.With.Message.Contains("исключённый расход узла 1"));
        Assert.That(FlowOrientation.Build(graph, new(1e-8, 1.2e-8)).Signs, Is.All.Zero);
    }

    [Test]
    public void RejectsSmallImbalanceNextToLargeBalancedFlows()
    {
        const double mainMass = 1e9;
        const double extraMass = 2e-8;
        var graph = CreateLine(mainMass, 0, mainMass);
        graph.AddNode(new Boundary(3, extraMass));
        graph.AddNode(new Boundary(4, -mainMass));
        graph.AddArc(CreatePipe(44, extraMass), 3, 2);
        graph.AddArc(CreatePipe(45, mainMass), 2, 4);

        Assert.That(() => FlowOrientation.Build(graph, new()),
            Throws.InvalidOperationException.With.Message.Contains("Невязка массового баланса узла 2"));
    }

    [Test]
    public void AcceptsBalancedParallelFlowsWithoutRoundingErrorFromSummation()
    {
        const int arcCount = 1000;
        const double massPerArc = 1000.1;
        const double external = 1000100;
        var graph = new Graph();
        graph.AddNode(new Boundary(1, external));
        graph.AddNode(new Boundary(2, -external));
        for (int i = 0; i < arcCount; i++)
            graph.AddArc(CreatePipe(i, massPerArc), 1, 2);

        Assert.That(FlowOrientation.Build(graph, new()).Outgoing[0], Has.Count.EqualTo(arcCount));
        // Представление 1000,1 в double даёт невязку около 2,27·10⁻¹¹ кг/с.
        Assert.That(() => FlowOrientation.Build(graph, new(BalanceTolerance: 1e-11)),
            Throws.InvalidOperationException.With.Message.Contains("Невязка массового баланса"));
    }

    [TestCase(0, "Невязка массового баланса")]
    [TestCase(double.MaxValue, "исключённый расход")]
    public void RejectsNonFiniteMassTotals(double zeroFlow, string diagnostic)
    {
        var graph = CreateLine(0, 0, double.MaxValue);
        graph.AddArc(CreatePipe(44, double.MaxValue), 1, 2);

        Assert.That(() => FlowOrientation.Build(graph, new(zeroFlow, double.MaxValue)),
            Throws.InvalidOperationException.With.Message.Contains(diagnostic));
    }

    [TestCase(1e100)]
    [TestCase(-1e100)]
    public void CountsLoopOnceInEachDirectionWithoutMaskingImbalance(double loopRate)
    {
        var graph = CreateLine(1, -1, 1);
        graph.AddArc(CreatePipe(5, loopRate), 1, 1);
        graph.AddArc(CreatePipe(7, 0), 2, 1);
        var orientation = FlowOrientation.Build(graph, new());

        Assert.That(orientation.Signs, Is.EqualTo(new[] { 1, Math.Sign(loopRate), 0 }));
        Assert.That(orientation.Incoming[0], Is.EqualTo(new[] { 1 }));
        Assert.That(orientation.Outgoing[0], Is.EqualTo(new[] { 0, 1 }));
        graph.Nodes[0].Model!.CalcFlow = new Flow(0, 2);
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.Build(graph, new()));
    }

    [TestCase(1, 1 + 1e-10)]
    [TestCase(double.NaN, 1)]
    [TestCase(1, double.PositiveInfinity)]
    public void RejectsNonFiniteOrUnequalArcEnds(double inlet, double outlet)
    {
        var graph = CreateLine(1, -1, inlet);
        graph.Arcs[0].Model!.OutletFlow = new Flow(0, outlet);

        Assert.That(() => FlowOrientation.Build(graph, new()),
            Throws.InvalidOperationException.With.Message.Contains("43"));
    }

    [Test]
    public void RejectsNonFiniteExternalFlow()
    {
        var graph = CreateLine(1, double.NaN, 1);

        Assert.That(() => FlowOrientation.Build(graph, new()),
            Throws.InvalidOperationException.With.Message.Contains("2"));
    }

    [Test]
    public void ChecksAbsoluteBalanceBeforeAndAfterDiscarding()
    {
        const double mass = 1024;
        var graph = CreateLine(mass + 1e-6, -mass, mass);
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.Build(graph, new()));
        Assert.DoesNotThrow(() => FlowOrientation.Build(graph, new(BalanceTolerance: 2e-6)));

        const double outlet = mass + 1.25e-8;
        graph.AddNode(new Boundary(3, -outlet));
        graph.AddArc(CreatePipe(3, outlet), 2, 3);
        graph.Nodes[0].Model!.CalcFlow = new Flow(0, mass);
        graph.Nodes[1].Model!.CalcFlow = new Flow(0, 0.4e-8);
        Assert.DoesNotThrow(() => FlowOrientation.Build(graph, new()));
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.Build(graph, new(1e-8)));
    }

    [Test]
    public void DiagnosesOutgoingMassWithoutInflowEvenWithinTolerance()
    {
        var graph = CreateLine(0, -0.5e-8, 0.5e-8);

        Assert.That(() => FlowOrientation.Build(graph, new()),
            Throws.InvalidOperationException.With.Message.Contains("приток"));
    }

    private static Graph CreateLine(double source, double sink, double mass)
    {
        var graph = new Graph();
        graph.AddNode(new Boundary(1, source));
        graph.AddNode(new Boundary(2, sink));
        graph.AddArc(CreatePipe(43, mass), 1, 2);
        return graph;
    }

    private static PipeModel CreatePipe(long id, double mass)
    {
        var flow = new Flow(0, mass);
        return new PipeModel(id, 1, 1, 0, 0) { InletFlow = flow, OutletFlow = flow };
    }

    private sealed class Boundary(long id, double mass) : INodeModel
    {
        public long Id => id;
        public bool IsProducer => false;
        public NodeBorderType BorderType => NodeBorderType.Pressure;
        public Flow Flow => default;
        public Flow CalcFlow { get; set; } = new(0, mass);
    }
}
