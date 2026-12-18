using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class BoundaryNodeTests
{
    private static readonly TestOil Oil = new(20e-6);

    [Test]
    public void FlowBoundariesApplySignsAndKeepInputSeparateFromCalculation()
    {
        var producer = ProducerModel.FromMassFlowRate(1, 17, Oil.Mixture, 300, 250_000);
        var consumer = ConsumerModel.FromMassFlowRate(2, 17, 200_000);

        Assert.That(producer.IsProducer, Is.True);
        Assert.That(consumer.IsProducer, Is.False);
        Assert.That(producer.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
        Assert.That(consumer.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
        Assert.That(producer.Flow, Is.EqualTo(new Flow(250_000, 17, 300, Oil.Mixture)));
        Assert.That(consumer.Flow, Is.EqualTo(new Flow(200_000, -17)));
        Assert.That(consumer.CalcFlow, Is.EqualTo(consumer.Flow));

        consumer.CalcFlow = new Flow(190_000, -17);

        Assert.That(consumer.Flow.Pressure, Is.EqualTo(200_000));
    }

    [TestCase(-1.0)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void FactoriesRejectInvalidBoundaryValues(double value)
    {
        Assert.Catch<ArgumentException>(() => ProducerModel.FromPressure(1, value, Oil.Mixture, 300));
        Assert.Catch<ArgumentException>(() => ProducerModel.FromPressure(1, 1e6, Oil.Mixture, value));
        Assert.Catch<ArgumentException>(() => ProducerModel.FromMassFlowRate(1, 1, Oil.Mixture, value));
        Assert.Catch<ArgumentException>(() => ConsumerModel.FromPressure(2, value));
        Assert.Catch<ArgumentException>(() => ProducerModel.FromMassFlowRate(1, value, Oil.Mixture, 300));
        Assert.Catch<ArgumentException>(() => ConsumerModel.FromMassFlowRate(2, value));
        Assert.Catch<ArgumentException>(() => ProducerModel.FromMassFlowRate(1, 17, Oil.Mixture, 300, value));
        Assert.Catch<ArgumentException>(() => ConsumerModel.FromMassFlowRate(2, 17, value));
    }

    [Test]
    public void SetBoundaryKeepsType()
    {
        var producerP = ProducerModel.FromPressure(1, 500_000, Oil.Mixture, 300);
        var consumerP = ConsumerModel.FromPressure(2, 200_000);
        var producerQ = ProducerModel.FromMassFlowRate(3, 17, Oil.Mixture, 310, 250_000);
        var consumerQ = ConsumerModel.FromMassFlowRate(4, 17, 200_000);
        var calc = new Flow(123_456, 7);
        consumerQ.CalcFlow = calc;

        producerP.SetBoundary(600_000);
        consumerP.SetBoundary(210_000);
        producerQ.SetBoundary(20);
        consumerQ.SetBoundary(25);

        Assert.That(producerP.BorderType, Is.EqualTo(NodeBorderType.Pressure));
        Assert.That(producerP.Flow, Is.EqualTo(new Flow(600_000, 0, 300, Oil.Mixture)));
        Assert.That(consumerP.BorderType, Is.EqualTo(NodeBorderType.Pressure));
        Assert.That(consumerP.Flow, Is.EqualTo(new Flow(210_000, 0)));
        Assert.That(producerQ.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
        Assert.That(producerQ.Flow, Is.EqualTo(new Flow(250_000, 20, 310, Oil.Mixture)));
        Assert.That(consumerQ.BorderType, Is.EqualTo(NodeBorderType.MassFlowRate));
        Assert.That(consumerQ.Flow, Is.EqualTo(new Flow(200_000, -25)));
        Assert.That(consumerQ.CalcFlow, Is.EqualTo(calc));

        foreach (var value in new[] { double.NaN, double.PositiveInfinity, -1 })
        {
            Assert.Catch<ArgumentException>(() => producerP.SetBoundary(value));
            Assert.Catch<ArgumentException>(() => consumerP.SetBoundary(value));
            Assert.Catch<ArgumentException>(() => producerQ.SetBoundary(value));
            Assert.Catch<ArgumentException>(() => consumerQ.SetBoundary(value));
        }

        Assert.Catch<ArgumentException>(() => producerP.SetBoundary(0));
        Assert.Catch<ArgumentException>(() => consumerP.SetBoundary(0));
        Assert.That(producerP.Flow.Pressure, Is.EqualTo(600_000));
        Assert.That(consumerQ.Flow.MassFlowRate, Is.EqualTo(-25));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StaticSolverBalancesSupplyAndDemand(bool pressureAtProducer)
    {
        const double fixedPressure = 500_000;
        // Re = 1000, поэтому λ = 64/Re, и горизонтальная секция теряет 170 Па.
        var flowRate = 850 * 1000 * 20e-6 * (Math.PI * 0.4 * 0.4 / 4) / 0.4;
        var producer = pressureAtProducer
            ? ProducerModel.FromPressure(1, fixedPressure, Oil.Mixture, 300)
            : ProducerModel.FromMassFlowRate(1, flowRate, Oil.Mixture, 300);
        var consumer = pressureAtProducer ? ConsumerModel.FromMassFlowRate(2, flowRate) : ConsumerModel.FromPressure(2, fixedPressure);
        var graph = new Graph();
        graph.AddNode(producer);
        graph.AddNode(consumer);
        var pipe = new PipeModel(3, length: 1000, diameter: 0.4, equivalentRoughness: 0.000125,
            elevationDifference: 0)
        {
            InletFlow = new Flow(fixedPressure, flowRate),
            OutletFlow = new Flow(fixedPressure, flowRate)
        };
        graph.AddArc(pipe, producer.Id, consumer.Id);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 1 });

        Assert.That(producer.CalcFlow.Pressure, Is.EqualTo(pressureAtProducer ? fixedPressure : fixedPressure + 170).Within(1e-8));
        Assert.That(consumer.CalcFlow.Pressure, Is.EqualTo(pressureAtProducer ? fixedPressure - 170 : fixedPressure).Within(1e-8));
        Assert.That(producer.CalcFlow.MassFlowRate, Is.EqualTo(flowRate).Within(1e-12));
        Assert.That(consumer.CalcFlow.MassFlowRate, Is.EqualTo(-flowRate).Within(1e-12));
    }
}

// Независимое заполнение для автономной гидравлики с несжимаемой нефтью (850 кг/м³).
internal sealed class TestOil
{
    private readonly OilPropertiesModel _model;
    public OilMixture Mixture { get; }

    public TestOil(double viscosity)
    {
        var oil = new OilPassport(1, 1, 850, 101325, null, new ViscosityData.Constant(viscosity), 2000, 260, 100);
        Mixture = new OilMixture([(oil, 1)]);
        _model = new OilPropertiesModel([oil]);
    }

    public Flow At(double pressure, double massFlow) => new Flow(pressure, massFlow, 300, Mixture).Bind(_model);

    public void Fill(Graph graph)
    {
        var reference = graph.Nodes.First(n => n.Model!.BorderType == NodeBorderType.Pressure).Model!.Flow.Pressure;
        foreach (var node in graph.Nodes)
        {
            var condition = node.Model!.Flow;
            node.Model.CalcFlow = At(condition.Pressure == 0 ? reference : condition.Pressure, condition.MassFlowRate);
        }

        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            model.InletFlow = At(arc.Start.Model!.CalcFlow.Pressure, model.InletFlow.MassFlowRate);
            model.OutletFlow = At(arc.End.Model!.CalcFlow.Pressure, model.OutletFlow.MassFlowRate);
        }
    }
}
