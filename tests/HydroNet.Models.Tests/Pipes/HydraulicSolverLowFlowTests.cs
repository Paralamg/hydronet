using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Models.Tests.Laws;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes;

public class HydraulicSolverLowFlowTests
{
    private static readonly TestOil Oil = new(1e-6);

    private const double SupplyPressure = 500_000;

    [Test]
    public void SmallPressureDropFollowsSmoothedLaw()
    {
        var first = new ValveModel(4, 1, 0.03);
        var second = new ValveModel(5, 1, 0.03);
        var graph = Connect(first, new JunctionModel(2));
        // Перепад точно представим в double, а каждая задвижка теряет половину.
        var drop = Math.ScaleB(1.0, -29);
        graph.AddNode(ConsumerModel.FromPressure(3, SupplyPressure - drop));
        graph.AddArc(second, 2, 3);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        var expected = SmoothedLaws.ValveFlow(drop / 2, SmoothedLaws.ValveCoefficient(0.03, 1, 850));
        Assert.That(first.InletFlow.MassFlowRate, Is.EqualTo(expected).Within(1e-6 * expected));
    }

    [TestCase(10_000)]
    [TestCase(-10_000)]
    public void IdleValveBranchDoesNotDestabilizeTheJunction(double drop)
    {
        var oil = new TestOil(20e-6);
        var junction = new JunctionModel(2);
        var inlet = new PipeModel(5, 1000, 0.4, 0.000125, 0);
        var outlet = new PipeModel(6, 1000, 0.4, 0.000125, 0);
        var valve = new ValveModel(7, 0.5, 150);
        var graph = Connect(inlet, junction, oil);
        graph.AddNode(ConsumerModel.FromPressure(3, SupplyPressure - drop));
        graph.AddNode(ConsumerModel.FromMassFlowRate(4, 0));
        graph.AddArc(outlet, 2, 3);
        graph.AddArc(valve, 2, 4);

        oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        // Между одинаковыми трубами давление равно среднему граничных давлений.
        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(SupplyPressure - drop / 2).Within(1e-6));
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero.Within(1e-8));
        Assert.That(outlet.InletFlow.MassFlowRate,
            Is.EqualTo(inlet.InletFlow.MassFlowRate).Within(1e-8));
    }

    [TestCase(0.1)]
    [TestCase(-0.001)]
    public void EqualPressuresDoNotLeaveSpuriousValveFlow(double initialFlow)
    {
        var valve = new ValveModel(3, 1, 0.03)
        {
            InletFlow = new(0, 850 * initialFlow),
            OutletFlow = new(0, 850 * initialFlow)
        };
        var graph = Connect(valve, ConsumerModel.FromPressure(2, SupplyPressure));
        var options = new HydraulicOptions { FlowRateAccuracy = 1e-10 };

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, options);

        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero.Within(options.FlowRateAccuracy));
    }

    [TestCase(0.0002)]
    [TestCase(-0.0002)]
    [TestCase(10000)]
    public void ValveStartsFromRestAndResolvesSmallPressureDifferences(double drop)
    {
        var valve = new ValveModel(3, 1, 0.03);
        var outlet = ConsumerModel.FromPressure(2, SupplyPressure - drop);
        var graph = Connect(valve, outlet);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        var actualDrop = SupplyPressure - outlet.Flow.Pressure;
        var expected = SmoothedLaws.ValveFlow(actualDrop, SmoothedLaws.ValveCoefficient(0.03, 1, 850));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(expected).Within(1e-8));
    }

    [TestCase(0, 0.1, 483464.3828295705)]
    [TestCase(0.01, 0, SupplyPressure)]
    public void ValveHandlesZeroFlowBeforeOrAfterCorrection(double initialFlow, double demand, double expectedPressure)
    {
        var valve = new ValveModel(3, 0.5, 150)
        {
            InletFlow = new(0, 850 * initialFlow),
            OutletFlow = new(0, 850 * initialFlow)
        };
        var outlet = ConsumerModel.FromMassFlowRate(2, 850 * demand);
        var graph = Connect(valve, outlet);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expectedPressure).Within(SmoothedLaws.Smoothing + 1e-6));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(850 * demand).Within(1e-8));
    }

    [TestCase(0, 0.1, 496284.0155571392)]
    [TestCase(0.1, 0, SupplyPressure)]
    public void PipeHandlesZeroFlowBeforeOrAfterCorrection(double initialFlow, double demand, double expectedPressure)
    {
        var pipe = new PipeModel(3, 1000, 0.5, 0.000125, 0)
        {
            InletFlow = new(0, 850 * initialFlow),
            OutletFlow = new(0, 850 * initialFlow)
        };
        var outlet = ConsumerModel.FromMassFlowRate(2, 850 * demand);
        var graph = Connect(pipe, outlet);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expectedPressure).Within(1e-6));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(850 * demand).Within(1e-8));
    }

    [Test]
    public void HydrostaticPipeRemainsAtRestWhileAnotherBranchIterates()
    {
        var pipe = new PipeModel(3, 1000, 0.5, 0.000125, 0.1);
        var graph = Connect(pipe, ConsumerModel.FromPressure(2, SupplyPressure - 850 * 9.81 * 0.1));
        graph.AddNode(ConsumerModel.FromPressure(4, 490_000));
        var valve = new ValveModel(5, 0.5, 150)
        {
            InletFlow = new(0, 850 * 0.1),
            OutletFlow = new(0, 850 * 0.1)
        };
        graph.AddArc(valve, 1, 4);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        Assert.That(pipe.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(
            SmoothedLaws.ValveFlow(10_000, SmoothedLaws.ValveCoefficient(150, 0.5, 850))).Within(1e-8));
    }

    // The pressures balance the shutoff head up to rounding, while the other branch keeps the solver iterating.
    [TestCase(new[] { 0.1, 0, -1e-5 })]
    [TestCase(new[] { 0.3, 0, -1e-5 })]
    [TestCase(new[] { 0.7, 0, -1e-5 })]
    [TestCase(new[] { 0.1, 0, 0, -1e-8 })]
    [TestCase(new[] { 0.3, 0, 0, -1e-8 })]
    [TestCase(new[] { 0.7, 0, 0, -1e-8 })]
    public void PumpAtShutoffHeadRemainsAtRestWhileAnotherBranchIterates(double[] head)
    {
        var pump = new PumpModel(3, head);
        var graph = Connect(pump, ConsumerModel.FromPressure(2, SupplyPressure + 850 * 9.81 * head[0]));
        graph.AddNode(ConsumerModel.FromPressure(4, 490_000));
        graph.AddArc(new ValveModel(5, 0.5, 150), 1, 4);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph);

        Assert.That(pump.InletFlow.MassFlowRate, Is.Zero);
    }

    private static Graph Connect(IArcModel arc, INodeModel outlet, TestOil? oil = null)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, SupplyPressure, (oil ?? Oil).Mixture, 300));
        graph.AddNode(outlet);
        graph.AddArc(arc, 1, 2);
        return graph;
    }
}
