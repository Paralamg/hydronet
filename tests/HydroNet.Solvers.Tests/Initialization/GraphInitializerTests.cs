using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Initialization;

public class GraphInitializerTests
{
    private const double Pressure = 1e6;
    private static readonly OilPassport A = new(1, 1, 850, Pressure, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPassport B = A with { Id = 2, SourceId = 2, HeatCapacity = 3000 };
    private static readonly OilPropertiesModel Properties = new([A, B]);
    private static readonly OilMixture FirstOil = new([(A, 1)]);
    private static readonly OilMixture SecondOil = new([(B, 1)]);

    [Test]
    public void FillAcrossDisconnectedNetworks()
    {
        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, Pressure, FirstOil, 293.15);
        var firstConsumer = ConsumerModel.FromMassFlowRate(2, 2);
        var secondProducer = ProducerModel.FromMassFlowRate(3, 8, SecondOil, 313.15, Pressure / 2);
        var secondConsumer = ConsumerModel.FromPressure(4, Pressure * 2);
        graph.AddNode(producer);
        graph.AddNode(firstConsumer);
        graph.AddNode(secondProducer);
        graph.AddNode(secondConsumer);
        var firstArc = new LinearArc(5) { InletFlow = new Flow(0, -6), OutletFlow = new Flow(0, 2) };
        var secondArc = new LinearArc(6);
        graph.AddArc(firstArc, 1, 2);
        graph.AddArc(secondArc, 3, 4);
        var before = producer.Flow;
        var secondBefore = secondProducer.Flow;
        var init = new GraphInitializer(Properties);

        init.Initialize(graph);

        var mixture = init.Fill.Mixture;
        Assert.That(mixture.Fractions[A.Id], Is.EqualTo(0.5));
        Assert.That(mixture.Fractions[B.Id], Is.EqualTo(0.5));
        Assert.That(init.Fill.Temperature, Is.EqualTo(305.15).Within(1e-9));
        Assert.That(producer.Flow, Is.EqualTo(before));
        Assert.That(secondProducer.Flow, Is.EqualTo(secondBefore));
        Assert.That(producer.Flow.PropertiesModel, Is.Null);
        Assert.That(firstConsumer.CalcFlow.Pressure, Is.EqualTo(Pressure));
        Assert.That(firstConsumer.CalcFlow.MassFlowRate, Is.EqualTo(-2));
        Assert.That(secondProducer.CalcFlow.Pressure, Is.EqualTo(Pressure / 2));
        Assert.That(secondProducer.CalcFlow.MassFlowRate, Is.EqualTo(8));
        Assert.That(secondArc.InletFlow.Pressure, Is.EqualTo(Pressure / 2));
        Assert.That(secondArc.OutletFlow.Pressure, Is.EqualTo(Pressure * 2));
        Assert.That(firstArc.InletFlow.MassFlowRate, Is.EqualTo(-2));
        Assert.That(firstArc.OutletFlow.MassFlowRate, Is.EqualTo(-2));
        var flows = graph.Nodes.Select(node => node.Model!.CalcFlow)
            .Concat(graph.Arcs.SelectMany(arc => new[] { arc.Model!.InletFlow, arc.Model.OutletFlow }));
        var states = new HashSet<IFluidState>(ReferenceEqualityComparer.Instance);
        foreach (var flow in flows)
        {
            Assert.That(flow.Mixture, Is.SameAs(mixture));
            Assert.That(flow.Temperature, Is.EqualTo(init.Fill.Temperature));
            Assert.That(flow.State.SpecificEnthalpy, Is.EqualTo(30_000).Within(1e-9));
            Assert.That(states.Add(flow.State), Is.True, "Каждый владелец получает собственный кеш.");
        }

        firstConsumer.CalcFlow = firstConsumer.CalcFlow with { Mixture = FirstOil, Temperature = 293.15 };
        Assert.That(init.Fill.Mixture, Is.SameAs(mixture));
        Assert.That(init.Fill.Temperature, Is.EqualTo(305.15).Within(1e-9));
    }

    [Test]
    public void NormalizesProducerFractionsAtLowerToleranceBoundary()
    {
        const double firstFraction = 0.1, secondFraction = 0.899999999999;
        const double temperature = 313.15;
        var mixture = new OilMixture([(A, firstFraction), (B, secondFraction)]);
        var graph = new Graph();
        var first = ProducerModel.FromPressure(1, Pressure, mixture, temperature);
        graph.AddNode(first);
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 0, mixture, temperature));
        graph.AddNode(ProducerModel.FromMassFlowRate(3, 10, mixture, temperature));
        var init = new GraphInitializer(Properties);

        init.Initialize(graph);

        var total = firstFraction + secondFraction;
        Assert.That(init.Fill.Mixture.Fractions[A.Id], Is.EqualTo(firstFraction / total).Within(1e-15));
        Assert.That(init.Fill.Mixture.Fractions[B.Id], Is.EqualTo(secondFraction / total).Within(1e-15));
        Assert.That(init.Fill.Mixture.Fractions.Values.Sum(), Is.EqualTo(1).Within(1e-15));
        Assert.That(init.Fill.Temperature, Is.EqualTo(temperature).Within(1e-12));
        Assert.That(first.Flow.Mixture, Is.SameAs(mixture));
    }

    [Test]
    public void NormalizesEachProducerBeforeGivingEqualMassWeights()
    {
        const double temperature = 313.15;
        var lower = new OilMixture([(A, 1 - 1e-12)]);
        var upper = new OilMixture([(B, 1 + 1e-12)]);
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pressure, lower, temperature));
        graph.AddNode(ProducerModel.FromMassFlowRate(2, 5, upper, temperature));
        var init = new GraphInitializer(Properties);

        init.Initialize(graph);

        Assert.That(init.Fill.Mixture.Fractions[A.Id], Is.EqualTo(0.5).Within(1e-15));
        Assert.That(init.Fill.Mixture.Fractions[B.Id], Is.EqualTo(0.5).Within(1e-15));
        Assert.That(init.Fill.Temperature, Is.EqualTo(temperature).Within(1e-12));
    }

    [Test]
    public void ReportsProducerWhoseMassFractionsAreOutsideTolerance()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(42, Pressure, new IncompleteMixture(), 313.15));
        var init = new GraphInitializer(new SourceProperties());

        Assert.That(() => init.Initialize(graph),
            Throws.ArgumentException.With.Message.Contains("42").And.Message.Contains("Сумма массовых долей"));
    }

    [Test]
    public void RepeatHydraulicsStartsWithLastCalculatedPressureAndFlow()
    {
        var graph = new Graph();
        var inlet = ProducerModel.FromPressure(1, Pressure, FirstOil, 293.15);
        var outlet = ConsumerModel.FromMassFlowRate(2, 2);
        var arc = new LinearArc(3);
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        graph.AddArc(arc, 1, 2);
        new GraphInitializer(Properties).Initialize(graph);
        var solver = new HydraulicSolver();
        solver.Solve(graph);
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(Pressure - 20));
        Assert.That(arc.InletFlow.MassFlowRate, Is.EqualTo(2));

        arc.InletFlow = arc.InletFlow with { Temperature = 310 };
        arc.OutletFlow = arc.OutletFlow with { Temperature = 310 };
        arc.Guesses.Clear();

        solver.Solve(graph);

        Assert.That(arc.Guesses, Is.EqualTo(new[] { (Pressure - 20, 2.0) }));
        Assert.That(arc.OutletFlow.Temperature, Is.EqualTo(310));
    }

    [Test]
    public void GraphWithoutProducersCannotBeFilled()
    {
        var graph = new Graph();
        graph.AddNode(ConsumerModel.FromPressure(1, Pressure));
        var init = new GraphInitializer(Properties);

        Assert.That(() => init.Initialize(graph), Throws.InvalidOperationException.With.Message.Contains("поставщик"));
    }

    [TestCase(293.15, false)]
    [TestCase(0, true)]
    [TestCase(double.NaN, true)]
    public void EveryProducerMustHaveMixtureAndTemperature(double temperature, bool hasMixture)
    {
        var graph = new Graph();
        var valid = ProducerModel.FromPressure(1, Pressure, FirstOil, 293.15);
        graph.AddNode(valid);
        graph.AddNode(new IncompleteProducer(new Flow(0, 0, temperature, hasMixture ? SecondOil : null)));
        var before = valid.CalcFlow;
        var init = new GraphInitializer(Properties);

        Assert.That(() => init.Initialize(graph), Throws.ArgumentException.With.Message.Contains("42"));
        Assert.That(valid.CalcFlow, Is.EqualTo(before));
        Assert.That(valid.CalcFlow.PropertiesModel, Is.Null);
    }

    [Test]
    public void ConflictingPassportIsRejectedBeforeCombiningFractions()
    {
        var graph = new Graph();
        var valid = ProducerModel.FromPressure(1, Pressure, FirstOil, 293.15);
        var conflict = new OilMixture([(A with { Density = 900 }, 1)]);
        graph.AddNode(valid);
        graph.AddNode(ProducerModel.FromMassFlowRate(42, 0, conflict, 313.15));
        var init = new GraphInitializer(Properties);

        Assert.That(() => init.Initialize(graph),
            Throws.ArgumentException.With.Message.Contains("42").And.Message.Contains("каталог"));
        Assert.That(valid.CalcFlow.PropertiesModel, Is.Null);
    }

    [Test]
    public void MissingPressureBoundaryIsReportedByHydraulics()
    {
        var graph = new Graph();
        var producer = ProducerModel.FromMassFlowRate(1, 0, FirstOil, 293.15);
        graph.AddNode(producer);
        var init = new GraphInitializer(Properties);

        init.Initialize(graph);

        Assert.That(init.Fill.Mixture.Fractions[A.Id], Is.EqualTo(1));
        Assert.That(() => new HydraulicSolver().Solve(graph),
            Throws.ArgumentException.With.Message.Contains("нет заданного давления"));
    }

    private sealed class IncompleteProducer(Flow flow) : INodeModel
    {
        public long Id => 42;
        public bool IsProducer => true;
        public NodeBorderType BorderType => NodeBorderType.MassFlowRate;
        public Flow Flow => flow;
        public Flow CalcFlow { get; set; }
    }

    private sealed class IncompleteMixture : IFluidMixture
    {
        public IReadOnlyDictionary<long, double> Fractions { get; } = new Dictionary<long, double> { [A.Id] = 0.9 };
    }

    private sealed class SourceProperties : IFluidPropertiesModel
    {
        public void Validate(IFluidMixture mixture) { }
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) => Properties.CreateMixture(fractions);
        public IFluidState CreateState(IFluidMixture mixture, double p, double t) => Properties.CreateState(FirstOil, p, t);
        public double Temperature(IFluidMixture mixture, double h) => Properties.Temperature(mixture, h);
    }

    private sealed class LinearArc(long id) : IArcModel, IHydraulicSolver
    {
        public long Id => id;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }
        public List<(double Pressure, double MassFlowRate)> Guesses { get; } = [];

        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

        public ArcParameters SolveHydraulic()
        {
            Guesses.Add((OutletFlow.Pressure, InletFlow.MassFlowRate));
            return new ArcParameters(InletFlow.Pressure - OutletFlow.Pressure - 10 * InletFlow.MassFlowRate, 1, -1, -10);
        }
    }
}
