using HydroNet.Abstractions.Models;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Transport;

public class StepFlowsTests
{
    [Test]
    public void IntegralDeterminesDirection()
    {
        var graph = OneNode();
        var reverse = AddLoop(graph, 11, 3, 3);
        var stopped = AddLoop(graph, 12, -2, -2);
        var wave = AddLoop(graph, 13, 1, 1);
        var flows = new StepFlows(graph, new HashSet<long> { 13 });
        flows.Capture();

        reverse.InletFlow = reverse.OutletFlow = new Flow(0, -1);
        stopped.InletFlow = stopped.OutletFlow = new Flow(0, 2);
        wave.InletFlow = wave.OutletFlow = new Flow(0, -4);
        flows.Complete(2);

        var orientation = FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8);
        Assert.That(flows.StartMass, Is.EqualTo(new[] { 2d, 0d, -3d }));
        Assert.That(orientation.ArcRates, Is.EqualTo(new[] { 1d, 0d, 0d }));
        Assert.That(orientation.Signs, Is.EqualTo(new[] { 1, 0, 0 }));
    }

    [Test]
    public void BothEndsIndependent()
    {
        var graph = OneNode();
        var wave = AddLoop(graph, 11, 3, -2);
        var node = graph.Nodes[0].Model!;
        node.CalcFlow = new Flow(0, 5);
        var flows = new StepFlows(graph, new HashSet<long> { 11 });
        flows.Capture();

        wave.InletFlow = new Flow(0, -1);
        wave.OutletFlow = new Flow(0, 2);
        node.CalcFlow = new Flow(0, -3);
        flows.Complete(2);

        Assert.That(flows.StartMass[0], Is.EqualTo(2));
        Assert.That(flows.EndMass[0], Is.Zero);
        Assert.That(flows.ExternalMass[0], Is.EqualTo(2));
        Assert.That(() => FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8), Throws.Nothing);

        flows.Capture();
        wave.OutletFlow = new Flow(0, double.PositiveInfinity);
        Assert.That(() => flows.Complete(2), Throws.InvalidOperationException);
    }

    [Test]
    public void ParallelAndLoop()
    {
        var graph = OneNode();
        var source = graph.Nodes[0].Model!;
        var sink = new Boundary(2);
        graph.AddNode(sink);
        graph.AddArc(Pipe(11, 3, 1), 1, 2);
        graph.AddArc(Pipe(12, -4, 2), 1, 2);
        AddLoop(graph, 13, -2, -3);
        sink.CalcFlow = new Flow(0, -3);
        var flows = new StepFlows(graph, new HashSet<long> { 11, 12, 13 });

        flows.Capture();
        flows.Complete(2);

        var orientation = FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8);
        const int node = 0;
        const int waveIndex = 2;
        Assert.That(orientation.Signs[waveIndex], Is.Zero);
        Assert.That(orientation.SupplyRates[node], Is.EqualTo(orientation.WithdrawalRates[node]));
        Assert.That(orientation.SupplyRates[node], Is.Positive);
        Assert.That(orientation.SupplyRates, Is.EqualTo(new[] { 6d, 3d }));
        Assert.That(orientation.WithdrawalRates, Is.EqualTo(new[] { 6d, 3d }));
        Assert.That(flows.ExternalMass.Sum(), Is.EqualTo(flows.StartMass.Sum() - flows.EndMass.Sum()));

        flows.Capture();
        source.CalcFlow = new Flow(0, 1);
        flows.Complete(2);
        Assert.That(() => FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8),
            Throws.InvalidOperationException.With.Message.Contains("Невязка"));
    }

    [Test]
    public void OrientationRequiresCompletedStepWithMatchingDuration()
    {
        var graph = OneNode();
        var flows = new StepFlows(graph, new HashSet<long>());
        flows.Capture();
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8));
        flows.Complete(2);
        Assert.Throws<InvalidOperationException>(() => FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8));
        Assert.DoesNotThrow(() => FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8));
    }

    [Test]
    public void AllowsResidualFromAcceptedLayer()
    {
        var graph = OneNode();
        var wave = AddLoop(graph, 11, 3, 1);
        var node = graph.Nodes[0].Model!;
        node.CalcFlow = new Flow(0, 2.00001);
        var flows = new StepFlows(graph, new HashSet<long> { 11 });
        flows.Capture();
        wave.OutletFlow = new Flow(0, 2);
        node.CalcFlow = new Flow(0, 1);
        flows.Complete(2);

        Assert.That(() => FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8), Throws.Nothing);
    }

    [Test]
    public void RejectsDifferentIntegratedEndsForNonWaveArc()
    {
        var graph = OneNode();
        AddLoop(graph, 11, 2, 1);
        var flows = new StepFlows(graph, new HashSet<long>());
        flows.Capture();
        flows.Complete(2);

        Assert.That(() => FlowOrientation.BuildDynamic(graph, flows, 2, 1e-8),
            Throws.InvalidOperationException.With.Message.Contains("дуги 11"));
    }

    private static Graph OneNode()
    {
        var graph = new Graph();
        graph.AddNode(new Boundary(1));
        return graph;
    }

    private static PipeModel AddLoop(Graph graph, long id, double inlet, double outlet)
    {
        var pipe = Pipe(id, inlet, outlet);
        graph.AddArc(pipe, 1, 1);
        return pipe;
    }

    private static PipeModel Pipe(long id, double inlet, double outlet) =>
        new(id, 1, 1, 0, 0) { InletFlow = new Flow(0, inlet), OutletFlow = new Flow(0, outlet) };

    private sealed class Boundary(long id) : INodeModel
    {
        public long Id => id;
        public bool IsProducer => false;
        public NodeBorderType BorderType => NodeBorderType.Pressure;
        public Flow Flow => default;
        public Flow CalcFlow { get; set; }
    }
}
