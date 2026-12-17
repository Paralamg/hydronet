using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class StaticSolverLowFlowTests
{
    private const double SupplyPressure = 500_000;

    [Test]
    public void SmallPressureDropAcrossTwoValvesStillDrivesMeasurableFlow()
    {
        var first = new ValveModel(4, 1, 0.03, 850);
        var second = new ValveModel(5, 1, 0.03, 850);
        var graph = Connect(first, new NodeModel(2));
        // Перепад точно представим в double, а каждая задвижка теряет половину.
        var drop = Math.ScaleB(1.0, -29);
        graph.AddNode(ConsumerModel.FromPressure(3, SupplyPressure - drop));
        graph.AddArc(second, 2, 3);

        new HydraulicSolver().Solve(graph);

        var expected = Math.PI / 4 * Math.Sqrt(drop / (850 * 0.03));
        Assert.That(first.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(expected).Within(1e-8));
    }

    [TestCase(10_000)]
    [TestCase(-10_000)]
    public void IdleValveBranchDoesNotDestabilizeTheJunction(double drop)
    {
        var junction = new NodeModel(2);
        var inlet = new PipeModel(5, 1000, 0.4, 0.000125, 0, 850, 20e-6);
        var outlet = new PipeModel(6, 1000, 0.4, 0.000125, 0, 850, 20e-6);
        var valve = new ValveModel(7, 0.5, 150, 850);
        var graph = Connect(inlet, junction);
        graph.AddNode(ConsumerModel.FromPressure(3, SupplyPressure - drop));
        graph.AddNode(ConsumerModel.FromFlowRate(4, 0));
        graph.AddArc(outlet, 2, 3);
        graph.AddArc(valve, 2, 4);

        new HydraulicSolver().Solve(graph);

        // Между одинаковыми трубами давление равно среднему граничных давлений.
        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(SupplyPressure - drop / 2).Within(1e-6));
        Assert.That(valve.InletFlow.StandardVolumetricFlowRate, Is.Zero.Within(1e-8));
        Assert.That(outlet.InletFlow.StandardVolumetricFlowRate,
            Is.EqualTo(inlet.InletFlow.StandardVolumetricFlowRate).Within(1e-8));
    }

    [TestCase(0.1)]
    [TestCase(-0.001)]
    public void EqualPressuresDoNotLeaveSpuriousValveFlow(double initialFlow)
    {
        var valve = new ValveModel(3, 1, 0.03, 850)
        {
            InletFlow = new(0, initialFlow),
            OutletFlow = new(0, initialFlow)
        };
        var graph = Connect(valve, ConsumerModel.FromPressure(2, SupplyPressure));
        var options = new HydraulicOptions { FlowRateAccuracy = 1e-10 };

        new HydraulicSolver().Solve(graph, options);

        Assert.That(valve.InletFlow.StandardVolumetricFlowRate, Is.Zero.Within(options.FlowRateAccuracy));
    }

    [TestCase(0.0002)]
    [TestCase(-0.0002)]
    [TestCase(10000)]
    public void ValveStartsFromRestAndResolvesSmallPressureDifferences(double drop)
    {
        var valve = new ValveModel(3, 1, 0.03, 850);
        var outlet = ConsumerModel.FromPressure(2, SupplyPressure - drop);
        var graph = Connect(valve, outlet);

        new HydraulicSolver().Solve(graph);

        var actualDrop = SupplyPressure - outlet.Flow.Pressure;
        var expected = Math.CopySign(Math.PI / 4 * Math.Sqrt(2 * Math.Abs(actualDrop) / (850 * 0.03)), drop);
        Assert.That(valve.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(expected).Within(1e-8));
    }

    [TestCase(0, 0.1, 483464.3828295705)]
    [TestCase(0.01, 0, SupplyPressure)]
    public void ValveHandlesZeroFlowBeforeOrAfterCorrection(double initialFlow, double demand, double expectedPressure)
    {
        var valve = new ValveModel(3, 0.5, 150, 850)
        {
            InletFlow = new(0, initialFlow),
            OutletFlow = new(0, initialFlow)
        };
        var outlet = ConsumerModel.FromFlowRate(2, demand);
        var graph = Connect(valve, outlet);

        new HydraulicSolver().Solve(graph);

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expectedPressure).Within(1e-6));
        Assert.That(valve.OutletFlow.StandardVolumetricFlowRate, Is.EqualTo(demand).Within(1e-8));
    }

    [TestCase(0, 0.1, 496284.0155571392)]
    [TestCase(0.1, 0, SupplyPressure)]
    public void PipeHandlesZeroFlowBeforeOrAfterCorrection(double initialFlow, double demand, double expectedPressure)
    {
        var pipe = new PipeModel(3, 1000, 0.5, 0.000125, 0, 850, 1e-6)
        {
            InletFlow = new(0, initialFlow),
            OutletFlow = new(0, initialFlow)
        };
        var outlet = ConsumerModel.FromFlowRate(2, demand);
        var graph = Connect(pipe, outlet);

        new HydraulicSolver().Solve(graph);

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(expectedPressure).Within(1e-6));
        Assert.That(pipe.OutletFlow.StandardVolumetricFlowRate, Is.EqualTo(demand).Within(1e-8));
    }

    [Test]
    public void HydrostaticPipeRemainsAtRestWhileAnotherBranchIterates()
    {
        var pipe = new PipeModel(3, 1000, 0.5, 0.000125, 0.1, 850, 1e-6);
        var graph = Connect(pipe, ConsumerModel.FromPressure(2, SupplyPressure - 850 * 9.81 * 0.1));
        graph.AddNode(ConsumerModel.FromPressure(4, 490_000));
        var valve = new ValveModel(5, 0.5, 150, 850)
        {
            InletFlow = new(0, 0.1),
            OutletFlow = new(0, 0.1)
        };
        graph.AddArc(valve, 1, 4);

        new HydraulicSolver().Solve(graph);

        Assert.That(pipe.InletFlow.StandardVolumetricFlowRate, Is.Zero);
        Assert.That(valve.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(0.07776600617463815).Within(1e-8));
    }

    private static Graph Connect(IArcModel arc, INodeModel outlet)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, SupplyPressure));
        graph.AddNode(outlet);
        graph.AddArc(arc, 1, 2);
        return graph;
    }
}
