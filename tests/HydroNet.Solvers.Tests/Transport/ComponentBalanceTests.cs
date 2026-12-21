using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Numerics;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Transport;

public class ComponentBalanceTests
{
    private const double Pressure = 1e6;
    private static readonly OilPassport A = new(1, 1, 800, Pressure, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPassport B = A with { Id = 2, SourceId = 2, Density = 900, HeatCapacity = 3000 };
    private static readonly OilPropertiesModel Properties = new([A, B]);
    private static readonly OilMixture First = new([(A, 1)]);
    private static readonly OilMixture Second = new([(B, 1)]);
    private static readonly InitialFill Fill = new(Second, 310);

    [Test]
    public void RecycleTwoNodes()
    {
        var graph = new Graph();
        var one = ConsumerModel.FromMassFlowRate(1, 0, Pressure);
        var two = ConsumerModel.FromMassFlowRate(2, 300, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(3, 100, First, 303.15, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(4, 200, Second, 313.15, Pressure));
        graph.AddNode(one);
        graph.AddNode(two);
        graph.AddArc(Pipe(1, 100), 3, 1);
        graph.AddArc(Pipe(2, 200), 4, 2);
        graph.AddArc(Pipe(3, 150), 1, 2);
        graph.AddArc(Pipe(4, 50), 2, 1);

        var result = new TransportSolver(Properties).Solve(graph, Fill);

        const double hA = 20_000, hB = 60_000;
        var a1 = one.CalcFlow.Mixture!.Fractions[A.Id];
        var a2 = two.CalcFlow.Mixture!.Fractions[A.Id];
        var b1 = one.CalcFlow.Mixture.Fractions[B.Id];
        var b2 = two.CalcFlow.Mixture.Fractions[B.Id];
        var h1 = one.CalcFlow.State.SpecificEnthalpy;
        var h2 = two.CalcFlow.State.SpecificEnthalpy;
        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(a1, Is.EqualTo(7d / 9).Within(1e-12));
        Assert.That(a2, Is.EqualTo(1d / 3).Within(1e-12));
        Assert.That(h2, Is.EqualTo((hA + 2 * hB) / 3).Within(1e-7));

        double residualA = Math.Max(Residual(100, 50 * a2, 150 * a1), Residual(0, 150 * a1, 350 * a2));
        double residualB = Math.Max(Residual(0, 50 * b2, 150 * b1), Residual(200, 150 * b1, 350 * b2));
        double energy = Math.Max(Residual(100 * hA, 50 * h2, 150 * h1), Residual(200 * hB, 150 * h1, 350 * h2));
        TestContext.WriteLine($"wA = {a1:G17}, {a2:G17}, h = {h1:G17}, {h2:G17} Дж/кг");
        TestContext.WriteLine($"Невязки A, B = {residualA:G17}, {residualB:G17} кг/с, энергии = {energy:G17} Вт");
        Assert.That(residualA, Is.LessThan(1e-10));
        Assert.That(residualB, Is.LessThan(1e-10));
        Assert.That(energy, Is.LessThan(1e-7));

        static double Residual(double feed, double recycle, double totalOut)
        {
            var balance = new CompensatedSum();
            balance.Add(feed);
            balance.Add(recycle);
            balance.Add(-totalOut);
            return Math.Abs(balance.Value);
        }
    }

    [Test]
    public void ParallelAndReversedArcsCarryLocalSuppliesToDownstreamNode()
    {
        var graph = new Graph();
        var one = ProducerModel.FromMassFlowRate(1, 100, First, 303.15, Pressure);
        var two = ProducerModel.FromMassFlowRate(2, 200, Second, 313.15, Pressure);
        var sink = ConsumerModel.FromMassFlowRate(3, 300, Pressure);
        graph.AddNode(sink);
        graph.AddNode(two);
        graph.AddNode(one);
        graph.AddArc(Pipe(1, 60), 1, 2);
        graph.AddArc(Pipe(2, 90), 1, 2);
        var reverse = Pipe(3, -50);
        graph.AddArc(reverse, 1, 2);
        graph.AddArc(Pipe(4, -300), 3, 2);

        var result = new TransportSolver(Properties).Solve(graph, Fill);

        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(one.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(7d / 9).Within(1e-12));
        Assert.That(reverse.InletFlow.Mixture, Is.SameAs(two.CalcFlow.Mixture));
        Assert.That(reverse.OutletFlow.Mixture, Is.SameAs(two.CalcFlow.Mixture));
        Assert.That(sink.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(1d / 3).Within(1e-12));
        Assert.That(sink.CalcFlow.State.SpecificEnthalpy, Is.EqualTo(140_000d / 3).Within(1e-7));
    }

    [Test]
    public void LargeSelfLoopCancelsWithoutLosingFeed()
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromMassFlowRate(2, 1, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 1, First, 303.15, Pressure));
        graph.AddNode(sink);
        var loop = Pipe(1, 1e20);
        graph.AddArc(loop, 2, 2);
        graph.AddArc(Pipe(2, -1), 2, 1);

        var result = new TransportSolver(Properties).Solve(graph, Fill);

        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(sink.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(1));
        Assert.That(loop.InletFlow.Mixture, Is.SameAs(sink.CalcFlow.Mixture));
        Assert.That(loop.OutletFlow.Temperature, Is.EqualTo(303.15).Within(1e-10));
    }

    [Test]
    public void IsolatedCycleUsesFillAndStoppedNodeKeepsItsState()
    {
        var graph = new Graph();
        var stopped = ConsumerModel.FromMassFlowRate(3, 0, Pressure);
        var before = new Flow(Pressure, 0, 290, First).Bind(Properties);
        stopped.CalcFlow = before;
        graph.AddNode(stopped);
        graph.AddNode(ConsumerModel.FromMassFlowRate(1, 0, Pressure));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0, Pressure));
        graph.AddArc(Pipe(1, 5), 1, 2);
        graph.AddArc(Pipe(2, 5), 2, 1);
        graph.AddArc(Pipe(3, 0), 3, 1);

        var isolated = new TransportSolver(Properties).Solve(graph, Fill);

        Assert.That(isolated.UnfedNodes, Is.EquivalentTo(new long[] { 1, 2 }));
        Assert.That(stopped.CalcFlow, Is.EqualTo(before));
        foreach (var flow in graph.Nodes.Skip(1).Select(n => n.Model!.CalcFlow)
                     .Concat(graph.Arcs.Take(2).SelectMany(a => new[] { a.Model!.InletFlow, a.Model.OutletFlow })))
        {
            Assert.That(flow.Mixture, Is.SameAs(Fill.Mixture));
            Assert.That(flow.Temperature, Is.EqualTo(Fill.Temperature));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RejectsNonConservativeLoopEvenBelowNodeBalanceTolerance(bool changeTemperature)
    {
        var graph = new Graph();
        var node = ConsumerModel.FromMassFlowRate(1, 0, Pressure);
        graph.AddNode(node);
        var loop = new ChangingArc(changeTemperature);
        graph.AddArc(loop, 1, 1);
        var before = (node.CalcFlow, loop.InletFlow, loop.OutletFlow);

        Assert.Throws<InvalidOperationException>(() => new TransportSolver(Properties).Solve(graph, Fill));
        Assert.That((node.CalcFlow, loop.InletFlow, loop.OutletFlow), Is.EqualTo(before));
    }

    [TestCase(0.1)]
    [TestCase(0.2)]
    public void DoesNotNormalizeAwayLossOfPrecisionInSmallFeed(double feed)
    {
        const double recycle = 1e8;
        var graph = new Graph();
        var source = ProducerModel.FromMassFlowRate(1, feed, First, 293.15, Pressure);
        var sink = ConsumerModel.FromMassFlowRate(2, feed, Pressure);
        graph.AddNode(source);
        graph.AddNode(sink);
        graph.AddArc(Pipe(1, recycle + feed), 1, 2);
        graph.AddArc(Pipe(2, recycle), 2, 1);
        var before = (source.CalcFlow, sink.CalcFlow);

        // Округление (recycle + feed) - recycle даёт ошибку доли около 10⁻⁷, больше предельного допуска 10⁻⁹.
        var error = Assert.Throws<InvalidOperationException>(() => new TransportSolver(Properties).Solve(graph, Fill));
        Assert.That(error!.Message, Does.Contain("Допуск долей").And.Contain("рециркуляц"));
        Assert.That((source.CalcFlow, sink.CalcFlow), Is.EqualTo(before));
    }

    private sealed class ChangingArc(bool changeTemperature) : IArcModel
    {
        public long Id => 1;
        public Flow InletFlow { get; set; } = new(Pressure, 1e-12);
        public Flow OutletFlow { get; set; } = new(Pressure, 1e-12);
        public double GetOutletTemperature(double inletTemperature) =>
            changeTemperature ? inletTemperature + 1 : inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) =>
            changeTemperature ? inletMixture : First;
    }

    private static PipeModel Pipe(long id, double flowRate) => new(id, 1, 1, 0, 0)
    {
        InletFlow = new Flow(Pressure, flowRate),
        OutletFlow = new Flow(Pressure / 2, flowRate)
    };
}
