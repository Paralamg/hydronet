using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Transport;

public class DynamicMixingTests
{
    private const double Pressure = 1e6;
    private static readonly OilPassport A = new(1, 1, 800, Pressure, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPassport B = A with { Id = 2, SourceId = 2, Density = 900, HeatCapacity = 3000 };
    private static readonly OilPropertiesModel Properties = new([A, B]);
    private static readonly OilMixture First = new([(A, 1)]);
    private static readonly OilMixture Second = new([(B, 1)]);
    private static readonly InitialFill Fill = new(Second, 313.15);

    [Test]
    public void SimultaneousSupplyAndWithdrawal()
    {
        var graph = new Graph();
        var node = ConsumerModel.FromMassFlowRate(1, 5, Pressure);
        graph.AddNode(node);
        var wave = new WaveStub();
        graph.AddArc(wave, 1, 1);

        Mix(graph, new Flow(Pressure, 2, 293, First), new Flow(Pressure, 3, 313, Second));

        Assert.That(node.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(0.4).Within(1e-12));
        Assert.That(wave.InletFlow.Mixture, Is.Null);
        Assert.That(node.CalcFlow.MassFlowRate, Is.EqualTo(-5));
    }

    [Test]
    public void RingMatchesSteady()
    {
        var graph = Ring();
        var wave = Pipe(11, 0);
        wave.OutletFlow = new Flow(Pressure, 3);
        graph.AddArc(wave, 2, 1);
        Mix(graph, null, new Flow(Pressure, 3, 313, Second));

        var steady = Ring();
        steady.AddNode(ProducerModel.FromMassFlowRate(3, 3, Second, 313, Pressure));
        steady.AddArc(Pipe(11, 3), 3, 1);
        new TransportSolver(Properties).Solve(steady, Fill);
        var reference = steady.Nodes[1].Model!.CalcFlow;
        var node = graph.Nodes[1].Model!;
        Assert.That(node.CalcFlow.Temperature, Is.EqualTo(reference.Temperature).Within(1e-9));
        Assert.That(node.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(0.4).Within(1e-12));
        Assert.That(graph.Arcs[0].Model!.OutletFlow.MassFlowRate, Is.EqualTo(-7));

        static Graph Ring()
        {
            var graph = new Graph();
            graph.AddNode(ProducerModel.FromMassFlowRate(1, 2, First, 293, Pressure));
            graph.AddNode(ConsumerModel.FromMassFlowRate(2, 5, Pressure));
            graph.AddArc(Pipe(1, -7), 2, 1);
            graph.AddArc(Pipe(2, 2), 2, 1);
            return graph;
        }
    }

    [Test]
    public void ResidualOutflowUsesPreviousNodeFluid()
    {
        var graph = new Graph();
        var source = ConsumerModel.FromPressure(1, Pressure);
        source.CalcFlow = new Flow(Pressure, 0, 301, First).Bind(Properties);
        graph.AddNode(source);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 1e-10, Pressure));
        graph.AddArc(Pipe(1, 1e-10), 1, 2);
        Mix(graph, null, null);
        Assert.That(graph.Nodes[1].Model!.CalcFlow.Mixture, Is.SameAs(First));
        Assert.That(source.CalcFlow.MassFlowRate, Is.Zero);
    }

    [Test]
    public void NoFeedKeepsState()
    {
        var graph = new Graph();
        for (int i = 1; i <= 3; i++)
        {
            var node = ConsumerModel.FromPressure(i, Pressure);
            node.CalcFlow = new Flow(Pressure, 0, 300, i == 2 ? Second : First).Bind(Properties);
            graph.AddNode(node);
        }
        var idle = graph.Nodes[2].Model!;
        var previous = idle.CalcFlow;
        graph.AddArc(Pipe(1, 2), 1, 2);
        graph.AddArc(Pipe(2, 2), 2, 1);
        Mix(graph, null, null);
        Assert.That(idle.CalcFlow.Mixture, Is.SameAs(previous.Mixture));
        Assert.That(graph.Arcs[0].Model!.OutletFlow.Mixture, Is.SameAs(First));
        Assert.That(graph.Arcs[1].Model!.OutletFlow.Mixture, Is.SameAs(Second));
    }

    [Test]
    public void ReversalUsesIntegratedDirectionAndPreservesInstantaneousFlow()
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromMassFlowRate(1, 5, Pressure);
        var source = ConsumerModel.FromPressure(2, Pressure);
        source.CalcFlow = new Flow(Pressure, 5, 293.15, First).Bind(Properties);
        graph.AddNode(sink);
        graph.AddNode(source);
        var pipe = Pipe(1, -5);
        graph.AddArc(pipe, 1, 2);
        var flows = new StepFlows(graph, new HashSet<long>());
        flows.Capture();
        pipe.InletFlow = pipe.OutletFlow = new Flow(Pressure, 1);
        source.CalcFlow = source.CalcFlow with { MassFlowRate = -1 };
        sink.CalcFlow = new Flow(Pressure, 1);
        flows.Complete(1);
        new DynamicMixing(Properties).Solve(FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8),
            [null], [null], 1e-8, default);

        Assert.That(sink.CalcFlow.Mixture, Is.SameAs(First));
        Assert.That(sink.CalcFlow.Temperature, Is.EqualTo(293.15));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(1));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(1));
        Assert.That(source.CalcFlow.MassFlowRate, Is.EqualTo(-1));
    }

    private sealed class WaveStub : IArcModel
    {
        public long Id => 11;
        public Flow InletFlow { get; set; } = new(Pressure, -2);
        public Flow OutletFlow { get; set; } = new(Pressure, 3);
        public double GetOutletTemperature(double inletTemperature) => throw new NotSupportedException();
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => throw new NotSupportedException();
    }

    private static PipeModel Pipe(long id, double rate) => new(id, 1, 1, 0, 0)
    {
        InletFlow = new Flow(Pressure, rate),
        OutletFlow = new Flow(Pressure, rate)
    };

    private static void Mix(Graph graph, Flow? start, Flow? end)
    {
        var flows = new StepFlows(graph, new HashSet<long> { 11 });
        flows.Capture();
        flows.Complete(1);
        var starts = new Flow?[graph.Arcs.Count];
        var ends = new Flow?[starts.Length];
        starts[^1] = start;
        ends[^1] = end;
        new DynamicMixing(Properties).Solve(FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8),
            starts, ends, 1e-8, default);
    }
}
