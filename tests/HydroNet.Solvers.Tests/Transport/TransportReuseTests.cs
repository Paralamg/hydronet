using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Transport;

public class TransportReuseTests
{
    private const double Pressure = 1e6;
    private const double Temperature = 300;
    private static readonly OilPassport A = new(1, 1, 800, Pressure, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPassport B = A with { Id = 2, SourceId = 2, Density = 900, HeatCapacity = 3000 };
    private static readonly OilPropertiesModel Properties = new([A, B]);
    private static readonly OilMixture First = new([(A, 1)]);
    private static readonly OilMixture Second = new([(B, 1)]);

    [Test]
    public void RepeatedMixingOfOneFluidAllocatesIndependentlyOfNetworkSize()
    {
        Assert.That(Allocated(2000), Is.EqualTo(Allocated(20)));

        static long Allocated(int arcs)
        {
            var graph = Chain(arcs);
            var forward = Integrate(graph);
            Drive(graph, -3);
            var backward = Integrate(graph);
            var orientation = new FlowOrientation(graph);
            var mixing = new DynamicMixing(Properties);
            var exits = new Flow?[arcs];
            for (var i = 0; i < 3; i++)
                Mix();
            var before = GC.GetAllocatedBytesForCurrentThread();
            Mix();
            return GC.GetAllocatedBytesForCurrentThread() - before;

            void Mix()
            {
                // Idle arcs change signs at almost every step, so the order of components is rebuilt every time.
                foreach (var flows in new[] { forward, backward })
                {
                    orientation.Update(flows, 1, 1e-8);
                    mixing.Solve(orientation, exits, exits, 1e-8, default);
                }
            }
        }
    }

    [Test]
    public void UpdatedOrientationMatchesNewOneAfterReversalAndFailure()
    {
        var graph = Chain(5);
        var orientation = new FlowOrientation(graph);
        foreach (var rate in new[] { 3.0, -2, double.NaN, -2, 0, 3 })
        {
            // NaN stands for a node imbalance: only the first arc carries the flow.
            var failure = double.IsNaN(rate);
            Drive(graph, failure ? 0 : rate);
            if (failure)
                SetRate(graph.Arcs[0].Model!, 7);
            var flows = Integrate(graph);
            if (failure)
            {
                Assert.Throws<InvalidOperationException>(() => orientation.Update(flows, 1, 1e-8));
                continue;
            }

            orientation.Update(flows, 1, 1e-8);
            var expected = FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8);
            Assert.That(orientation.Signs, Is.EqualTo(expected.Signs));
            Assert.That(orientation.ArcRates, Is.EqualTo(expected.ArcRates));
            Assert.That(orientation.Components, Is.EqualTo(expected.Components));
            Assert.That(orientation.Incoming, Is.EqualTo(expected.Incoming));
            Assert.That(orientation.Outgoing, Is.EqualTo(expected.Outgoing));
            Assert.That(orientation.SupplyRates, Is.EqualTo(expected.SupplyRates));
            Assert.That(orientation.WithdrawalRates, Is.EqualTo(expected.WithdrawalRates));
            Assert.That(orientation.ExternalFlows, Is.EqualTo(expected.ExternalFlows));
        }
    }

    [Test]
    public void ReusedMixingForgetsFluidOfPreviousStep()
    {
        var graph = Chain(5);
        var flows = Integrate(graph);
        var orientation = FlowOrientation.BuildDynamic(graph, flows, 1, 1e-8);
        var mixing = new DynamicMixing(Properties);
        var exits = new Flow?[graph.Arcs.Count];
        foreach (var mixture in new[] { First, Second, First })
        {
            ((ProducerModel)graph.Nodes[0].Model!).SetSupply(mixture, Temperature);
            mixing.Solve(orientation, exits, exits, 1e-8, default);
            Assert.That(graph.Nodes.Select(node => node.Model!.CalcFlow.Mixture), Is.All.SameAs(mixture));
        }
    }

    [Test]
    public void OnlyRepeatedUniformBalanceSkipsFullCheck()
    {
        var buffers = new TransportBuffers(new Graph());
        var node = new Flow(Pressure, 0, Temperature, First).Bind(Properties);
        buffers.Inflows.Add(node with { MassFlowRate = 5 });

        Assert.That(IsBalanced(5), Is.False, "first node with the fluid");
        Assert.That(IsBalanced(5), Is.True);
        Assert.That(IsBalanced(5.1), Is.False, "imbalance");
        Assert.That(IsBalanced(double.NaN), Is.False);

        buffers.Inflows[0] = buffers.Inflows[0] with { Temperature = Temperature + 1 };
        Assert.That(IsBalanced(5), Is.False, "temperature");
        buffers.Inflows[0] = node with { MassFlowRate = 5, Mixture = Second };
        Assert.That(IsBalanced(5), Is.False, "mixture");
        buffers.Inflows[0] = node with { MassFlowRate = 5, Pressure = 2 * Pressure };
        Assert.That(IsBalanced(5), Is.False, "pressure");

        bool IsBalanced(double outflow) => buffers.IsBalanced(Properties, node, 5, outflow, 1e-8);
    }

    // Producer, arcs of 3 kg/s in series and a consumer.
    private static Graph Chain(int arcs)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 3, First, Temperature, Pressure));
        for (var i = 2; i <= arcs; i++)
            graph.AddNode(new JunctionModel(i, Pressure));
        graph.AddNode(ConsumerModel.FromMassFlowRate(arcs + 1, 3, Pressure));
        foreach (var node in graph.Nodes)
            node.Model!.CalcFlow = (node.Model.CalcFlow with { Mixture = First, Temperature = Temperature }).Bind(Properties);
        for (var i = 1; i <= arcs; i++)
        {
            var pipe = new PipeModel(i, 1, 1, 0, 0);
            SetRate(pipe, 3);
            graph.AddArc(pipe, i, i + 1);
        }
        return graph;
    }

    private static void Drive(Graph graph, double rate)
    {
        foreach (var arc in graph.Arcs)
            SetRate(arc.Model!, rate);
        graph.Nodes[0].Model!.CalcFlow = graph.Nodes[0].Model!.CalcFlow with { MassFlowRate = rate };
        graph.Nodes[^1].Model!.CalcFlow = graph.Nodes[^1].Model!.CalcFlow with { MassFlowRate = -rate };
    }

    private static void SetRate(IArcModel arc, double rate) =>
        arc.InletFlow = arc.OutletFlow = new Flow(Pressure, rate, Temperature, First).Bind(Properties);

    private static StepFlows Integrate(Graph graph)
    {
        var flows = new StepFlows(graph, new HashSet<long>());
        flows.Capture();
        flows.Complete(1);
        return flows;
    }
}
