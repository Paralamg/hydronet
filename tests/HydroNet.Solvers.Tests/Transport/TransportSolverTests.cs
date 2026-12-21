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

public class TransportSolverTests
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
    public void BlendAndPropagate()
    {
        var graph = new Graph();
        var node = ConsumerModel.FromMassFlowRate(3, 0, Pressure);
        var sink = ConsumerModel.FromMassFlowRate(4, 1700, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 800, First, 293.15, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 900, Second, 313.15, Pressure));
        graph.AddNode(node);
        graph.AddNode(sink);
        graph.AddArc(Pipe(1, 800), 1, 3);
        graph.AddArc(Pipe(2, 900), 2, 3);
        var pipe = Pipe(3, 1700);
        graph.AddArc(pipe, 3, 4);

        var result = new TransportSolver(Properties).Solve(graph, Fill);

        var entry = pipe.InletFlow;
        var exit = pipe.OutletFlow;
        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(node.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(8d / 17).Within(1e-12));
        Assert.That(node.CalcFlow.Mixture.Fractions[B.Id], Is.EqualTo(9d / 17).Within(1e-12));
        Assert.That(node.CalcFlow.State.Density, Is.EqualTo(850).Within(1e-9));
        Assert.That(entry.Mixture, Is.SameAs(node.CalcFlow.Mixture));
        Assert.That(exit.Mixture, Is.SameAs(entry.Mixture));
        Assert.That(sink.CalcFlow.Mixture, Is.SameAs(exit.Mixture));
        Assert.That(node.CalcFlow.Temperature, Is.EqualTo(293.15 + 54000d / 4300).Within(1e-8));
        Assert.That(sink.CalcFlow.State.SpecificEnthalpy * 1700, Is.EqualTo(54e6).Within(1e-6));
        Assert.That(entry.State, Is.Not.SameAs(exit.State));
        Assert.That(entry.Pressure, Is.EqualTo(Pressure));
        Assert.That(exit.Pressure, Is.EqualTo(Pressure / 2));
        Assert.That(exit.MassFlowRate, Is.EqualTo(1700));
    }

    [Test]
    public void AllowsTemperatureRoundingNearEnthalpyReference()
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromMassFlowRate(3, 2000, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 1000, First, 293.1499, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 1000, Second, 293.1501, Pressure));
        graph.AddNode(sink);
        graph.AddArc(Pipe(1, 1000), 1, 3);
        graph.AddArc(Pipe(2, 1000), 2, 3);

        new TransportSolver(Properties).Solve(graph, Fill, new(BalanceTolerance: 1e-12));

        Assert.That(sink.CalcFlow.Temperature, Is.EqualTo(293.15002).Within(1e-12));
        Assert.That(sink.CalcFlow.State.SpecificEnthalpy, Is.EqualTo(0.05).Within(2e-10));
    }

    [Test]
    public void AddsLocalSupplyAndWithdrawsOnlyTheLocalBlend()
    {
        var graph = new Graph();
        var local = ProducerModel.FromMassFlowRate(2, 1, Second, 313.15, Pressure);
        local.CalcFlow = new Flow(Pressure, 1, 280, First);
        var withdrawal = ProducerModel.FromPressure(3, Pressure, Second, 313.15);
        withdrawal.CalcFlow = new Flow(Pressure, -2);
        var sink = ConsumerModel.FromMassFlowRate(4, 2, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 3, First, 293.15, Pressure));
        graph.AddNode(local);
        graph.AddNode(withdrawal);
        graph.AddNode(sink);
        graph.AddArc(Pipe(1, 3), 1, 2);
        graph.AddArc(Pipe(2, 4), 2, 3);
        graph.AddArc(Pipe(3, 2), 3, 4);

        new TransportSolver(Properties).Solve(graph, Fill);

        Assert.That(sink.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(0.75));
        Assert.That(sink.CalcFlow.State.SpecificEnthalpy, Is.EqualTo(15_000).Within(1e-8));
        Assert.That(withdrawal.CalcFlow.MassFlowRate, Is.EqualTo(-2));
        Assert.That(withdrawal.CalcFlow.Mixture, Is.SameAs(local.CalcFlow.Mixture));
        Assert.That(withdrawal.Flow.Mixture, Is.SameAs(Second));
    }

    [Test]
    public void ReverseUsesFillOnConsumerAndBothOutletMethodsAtActualExit()
    {
        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, Pressure, First, 293.15);
        var consumer = ConsumerModel.FromPressure(2, Pressure / 2);
        graph.AddNode(producer);
        graph.AddNode(consumer);
        var arc = new TestArc();
        graph.AddArc(arc, 1, 2);
        var solver = new TransportSolver(Properties);
        producer.CalcFlow = new Flow(Pressure, 2);
        consumer.CalcFlow = new Flow(Pressure / 2, -2);
        solver.Solve(graph, Fill);
        Assert.That(consumer.CalcFlow.Mixture, Is.SameAs(First));

        producer.CalcFlow = producer.CalcFlow with { MassFlowRate = -2 };
        consumer.CalcFlow = consumer.CalcFlow with { MassFlowRate = 2 };
        arc.InletFlow = arc.InletFlow with { MassFlowRate = -2 };
        arc.OutletFlow = arc.OutletFlow with { MassFlowRate = -2 };
        arc.Temperature = value => value + 1;
        arc.Mixture = mixture => ReferenceEquals(mixture, Second) ? First : Second;
        solver.Solve(graph, Fill);

        Assert.That(arc.OutletFlow.Mixture, Is.SameAs(Second));
        Assert.That(arc.OutletFlow.Temperature, Is.EqualTo(313.15).Within(1e-10));
        Assert.That(arc.InletFlow.Mixture, Is.SameAs(First));
        Assert.That(arc.InletFlow.Temperature, Is.EqualTo(314.15).Within(1e-10));
        Assert.That(producer.CalcFlow.Temperature, Is.EqualTo(314.15).Within(1e-10));
        Assert.That(producer.CalcFlow.Mixture, Is.SameAs(First));
        Assert.That(arc.InletFlow.Pressure, Is.EqualTo(Pressure));
        Assert.That(arc.OutletFlow.Pressure, Is.EqualTo(Pressure / 2));
        Assert.That(arc.InletFlow.MassFlowRate, Is.EqualTo(-2));
        Assert.That(arc.OutletFlow.MassFlowRate, Is.EqualTo(-2));
    }

    [TestCase(2, double.NaN, Pressure)]
    [TestCase(-2, Pressure, double.NaN)]
    [TestCase(2, 0, Pressure)]
    [TestCase(-2, Pressure, double.PositiveInfinity)]
    [TestCase(2, Pressure, -1)]
    [TestCase(-2, 0, Pressure)]
    public void InvalidActiveArcPressureDoesNotPublishFlows(double mass, double startPressure, double endPressure)
    {
        var arc = new TestArc
        {
            InletFlow = new Flow(startPressure, mass, 300, Second).Bind(Properties),
            OutletFlow = new Flow(endPressure, mass, 305, First).Bind(Properties)
        };
        var graph = Line(arc);
        var start = graph.Nodes[0].Model!;
        var end = graph.Nodes[1].Model!;
        start.CalcFlow = new Flow(Pressure, mass, 300, Second).Bind(Properties);
        end.CalcFlow = new Flow(Pressure, -mass, 305, First).Bind(Properties);
        var before = (start.CalcFlow, end.CalcFlow, arc.InletFlow, arc.OutletFlow);

        Assert.Throws<InvalidOperationException>(() => new TransportSolver(Properties).Solve(graph, Fill));
        Assert.That((start.CalcFlow, end.CalcFlow, arc.InletFlow, arc.OutletFlow), Is.EqualTo(before));
    }

    [TestCase(0)]
    [TestCase(1e-9)]
    public void InactiveFlowKeepsItsLastState(double mass)
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromMassFlowRate(2, mass, Pressure);
        sink.CalcFlow = new Flow(Pressure, -mass, 310, Second).Bind(Properties);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, mass, First, 300, Pressure));
        graph.AddNode(sink);
        var arc = Pipe(1, mass);
        arc.InletFlow = new Flow(Pressure, mass, 290, First).Bind(Properties);
        arc.OutletFlow = new Flow(Pressure / 2, mass, 295, Second).Bind(Properties);
        graph.AddArc(arc, 1, 2);
        var before = (sink.CalcFlow, arc.InletFlow, arc.OutletFlow);

        new TransportSolver(Properties).Solve(graph, Fill, new(1e-9));

        Assert.That((sink.CalcFlow, arc.InletFlow, arc.OutletFlow), Is.EqualTo(before));
    }

    [Test]
    public void NormalizesEachSupplyBeforeMixing()
    {
        var graph = new Graph();
        var low = new OilMixture([(A, 1 - 1e-12)]);
        var high = new OilMixture([(B, 1 + 1e-12)]);
        var sink = ConsumerModel.FromMassFlowRate(3, 2, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 1, low, 313.15, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 1, high, 313.15, Pressure));
        graph.AddNode(sink);
        graph.AddArc(Pipe(1, 1), 1, 3);
        graph.AddArc(Pipe(2, 1), 2, 3);

        new TransportSolver(Properties).Solve(graph, Fill);

        Assert.That(sink.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(0.5).Within(1e-15));
        Assert.That(sink.CalcFlow.Temperature, Is.EqualTo(313.15).Within(1e-12));
    }

    [Test]
    public void RejectsConflictingPassportEvenAtStoppedProducerBeforePropagating()
    {
        var graph = Line(new TestArc { Temperature = _ => throw new AssertionException("Перенос начался") });
        var conflict = new OilMixture([(A with { Density = 900 }, 1 - 1e-12)]);
        graph.AddNode(ProducerModel.FromMassFlowRate(3, 0, conflict, 293.15, Pressure));

        Assert.That(() => new TransportSolver(Properties).Solve(graph, Fill),
            Throws.ArgumentException.With.Message.Contains("каталог"));
    }

    [Test]
    public void CancelDuringPropagationDoesNotPublishAnyFlows()
    {
        using var cts = new CancellationTokenSource();
        var arc = new TestArc { Temperature = t => { cts.Cancel(); return t; } };
        var graph = Line(arc);
        var source = graph.Nodes[0].Model!;
        source.CalcFlow = new Flow(Pressure, 2, 305, Second);
        var before = (source.CalcFlow, arc.InletFlow, arc.OutletFlow);

        Assert.Throws<OperationCanceledException>(() =>
            new TransportSolver(Properties).Solve(graph, Fill, token: cts.Token));
        Assert.That((source.CalcFlow, arc.InletFlow, arc.OutletFlow), Is.EqualTo(before));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ChecksComponentAndEnergyBalancesBeforePublication(bool changeComposition)
    {
        var graph = new Graph();
        var sink = ConsumerModel.FromMassFlowRate(3, 2, Pressure);
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 1, First, 293.15, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 1, Second, 313.15, Pressure));
        graph.AddNode(sink);
        var pipe = Pipe(1, 1);
        graph.AddArc(pipe, 1, 3);
        graph.AddArc(Pipe(2, 1), 2, 3);

        Assert.Throws<InvalidOperationException>(() =>
            new TransportSolver(new InconsistentModel(changeComposition)).Solve(graph, Fill));
        Assert.That(sink.CalcFlow.Mixture, Is.Null);
        Assert.That(pipe.OutletFlow.Mixture, Is.Null);
    }

    private static Graph Line(TestArc arc)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 2, First, 293.15, Pressure));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 2, Pressure));
        graph.AddArc(arc, 1, 2);
        return graph;
    }

    private sealed class TestArc : IArcModel
    {
        public long Id => 1;
        public Flow InletFlow { get; set; } = new(Pressure, 2);
        public Flow OutletFlow { get; set; } = new(Pressure / 2, 2);
        public Func<double, double> Temperature { get; set; } = t => t;
        public Func<IFluidMixture, IFluidMixture> Mixture { get; set; } = mix => mix;
        public double GetOutletTemperature(double inletTemperature) => Temperature(inletTemperature);
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => Mixture(inletMixture);
    }

    private sealed class InconsistentModel(bool changeComposition) : IFluidPropertiesModel
    {
        public void Validate(IFluidMixture mixture) => Properties.Validate(mixture);
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) =>
            changeComposition ? First : Properties.CreateMixture(fractions);
        public IFluidState CreateState(IFluidMixture mixture, double p, double t) => Properties.CreateState(mixture, p, t);
        public double Temperature(IFluidMixture mixture, double h) =>
            Properties.Temperature(mixture, h) + (mixture.Fractions.Count > 1 ? 1 : 0);
    }

    private static PipeModel Pipe(long id, double flowRate) => new(id, 1, 1, 0, 0)
    {
        InletFlow = new Flow(Pressure, flowRate),
        OutletFlow = new Flow(Pressure / 2, flowRate)
    };
}
