using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class PipeModelTests
{
    private static readonly TestOil Oil = new(KinematicViscosity);

    private const double Diameter = 0.4;
    private const double KinematicViscosity = 20e-6;
    private const double InletPressure = 1_000_000;
    private const double OutletPressure = 750_000;

    // Эталонные перепады получены из dunlop_combiner<isaev> и формулы импульса victorsouth/pde_solvers.
    [TestCase(0.0, 100062.0)]
    [TestCase(0.5, 100062.048875)]
    [TestCase(1.0, 100062.1955)]
    [TestCase(1000.0, 100257.5)]
    [TestCase(2000.0, 100453.0)]
    [TestCase(3000.0, 100969.84151952853)]
    [TestCase(-3000.0, 99154.158480471466)]
    [TestCase(4000.0, 102040.56521795999)]
    [TestCase(80000.0, 491156.90418178495)]
    [TestCase(-80000.0, -291032.90418178495)]
    public void PressureDropMatchesYuzhaninReference(double reynolds, double expectedDrop)
    {
        var pipe = CreatePipe(FlowAt(reynolds));

        var equation = pipe.SolveHydraulic();
        var pressureDrop = InletPressure - OutletPressure - equation.Factor;

        Assert.That(pressureDrop, Is.EqualTo(expectedDrop).Within(1e-8));
    }

    [TestCase(0.5)]
    [TestCase(1000)]
    [TestCase(3000)]
    [TestCase(-3000)]
    [TestCase(80000)]
    [TestCase(-80000)]
    public void AnalyticalDerivativesMatchCentralDifferences(double reynolds)
    {
        var flowRate = FlowAt(reynolds);
        var pipe = CreatePipe(flowRate);
        var equation = pipe.SolveHydraulic();

        var flowStep = Math.Abs(flowRate) * 1e-4;
        // Гидростатический перепад компенсирован, чтобы не терять точность при малом трении.
        var plus = CreatePipe(flowRate + flowStep, InletPressure - 100062).SolveHydraulic().Factor;
        var minus = CreatePipe(flowRate - flowStep, InletPressure - 100062).SolveHydraulic().Factor;
        var flowDerivative = (plus - minus) / (2 * flowStep);

        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure + 1 };
        var inletPlus = pipe.SolveHydraulic().Factor;
        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure - 1 };
        var inletMinus = pipe.SolveHydraulic().Factor;
        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure };

        pipe.OutletFlow = pipe.OutletFlow with { Pressure = OutletPressure + 1 };
        var outletPlus = pipe.SolveHydraulic().Factor;
        pipe.OutletFlow = pipe.OutletFlow with { Pressure = OutletPressure - 1 };
        var outletMinus = pipe.SolveHydraulic().Factor;

        Assert.That(flowDerivative, Is.EqualTo(equation.FlowRateDerivative).Within(1e-4).Percent);
        Assert.That((inletPlus - inletMinus) / 2, Is.EqualTo(equation.InletPressureDerivative).Within(1e-9));
        Assert.That((outletPlus - outletMinus) / 2, Is.EqualTo(equation.OutletPressureDerivative).Within(1e-9));
    }

    [Test]
    public void ZeroFlowHasHydrostaticDropAndZeroFlowDerivative()
    {
        var pipe = CreatePipe(0);

        Assert.That(pipe.SolveHydraulic().FlowRateDerivative, Is.Zero);
        Assert.That(pipe.InletFlow, Is.EqualTo(Oil.At(InletPressure, 0)));
        Assert.That(pipe.OutletFlow, Is.EqualTo(Oil.At(OutletPressure, 0)));
    }

    [Test]
    public void ConstructorRejectsZeroDiameter()
    {
        Assert.Catch<ArgumentException>(() => new PipeModel(1, 1000, 0, 0.000125, 12));
    }

    [Test]
    public void StaticSolverFindsOutletPressureForPrescribedFlow()
    {
        var flowRate = FlowAt(3000);
        var inlet = new NodeModel(2, NodeBorderType.Pressure, new(InletPressure, 0));
        var outlet = new NodeModel(3, NodeBorderType.MassFlowRate, new(OutletPressure, -flowRate));
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        graph.AddArc(CreatePipe(flowRate), inlet.Id, outlet.Id);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 1 });

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(InletPressure - 100969.84151952853).Within(1e-8));
        Assert.That(inlet.CalcFlow.MassFlowRate, Is.EqualTo(flowRate).Within(1e-12));
    }

    // Условия из IncreasesPressureLoss_WithIncreasingFlowRate (pde_solvers/testing/test_iso_nonbaro_hydro.h).
    // Эталон в Па рассчитан на функции сопротивления Южанина с девятью шагами Эйлера.
    [TestCase(0.1, 3715.9844428617507)]
    [TestCase(0.3, 30804.362319812179)]
    [TestCase(0.5, 83794.752854534425)]
    [TestCase(0.7, 162661.85581929144)]
    public void StaticSolverPressureDropMatchesYuzhaninReference(double flowRate, double expectedDrop)
    {
        var oil = new TestOil(1e-6);
        flowRate *= 850;
        const double inletPressure = 5_000_000;
        const double pressureTolerance = 1e-8;
        var producer = ProducerModel.FromPressure(1, inletPressure, oil.Mixture, 300);
        var consumer = ConsumerModel.FromMassFlowRate(2, flowRate);
        var pipe = new PipeModel(id: 3, length: 1000, diameter: 0.5, equivalentRoughness: 0.125e-3,
            elevationDifference: 0)
        {
            InletFlow = new Flow(inletPressure, flowRate),
            OutletFlow = new Flow(inletPressure, flowRate)
        };
        var graph = new Graph();
        graph.AddNode(producer);
        graph.AddNode(consumer);
        graph.AddArc(pipe, producer.Id, consumer.Id);

        oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions
        {
            PressureAccuracy = pressureTolerance,
            FlowRateAccuracy = 1e-12
        });

        var pressureDrop = producer.CalcFlow.Pressure - consumer.CalcFlow.Pressure;
        Assert.That(pressureDrop, Is.EqualTo(expectedDrop).Within(pressureTolerance));
    }

    private static double FlowAt(double reynolds) =>
        850 * reynolds * KinematicViscosity * (Math.PI * Diameter * Diameter / 4) / Diameter;

    private static PipeModel CreatePipe(double flowRate, double outletPressure = OutletPressure) =>
        new(id: 1, length: 1000, diameter: Diameter, equivalentRoughness: 0.000125,
            elevationDifference: 12,
            resistanceMultiplier: 1.15)
        {
            InletFlow = Oil.At(InletPressure, flowRate),
            OutletFlow = Oil.At(outletPressure, flowRate)
        };

    private sealed class NodeModel(long id, NodeBorderType borderType, Flow flow) : INodeModel
    {
        public long Id { get; } = id;
        public bool IsProducer => false;
        public NodeBorderType BorderType { get; } = borderType;
        public Flow Flow { get; } = flow;
        public Flow CalcFlow { get; set; }
    }
}
