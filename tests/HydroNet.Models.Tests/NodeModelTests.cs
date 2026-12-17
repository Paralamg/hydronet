using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class NodeModelTests
{
    [Test]
    public void StaticSolverConservesFlowAndFindsPressureAtJunction()
    {
        const double supplyPressure = 500_000;
        const double firstDemand = 0.001;
        const double secondDemand = 0.002;
        const double diameter = 0.4;
        const double density = 850;
        const double viscosity = 20e-6;
        const double inletLength = 1000;
        const double firstBranchLength = 500;
        const double secondBranchLength = 750;

        var graph = new Graph();
        var producer = ProducerModel.FromPressure(10, supplyPressure);
        var junction = new NodeModel(40);
        var firstConsumer = ConsumerModel.FromFlowRate(20, firstDemand);
        var secondConsumer = ConsumerModel.FromFlowRate(30, secondDemand);
        graph.AddNode(junction);
        graph.AddNode(firstConsumer);
        graph.AddNode(producer);
        graph.AddNode(secondConsumer);

        var inlet = CreatePipe(1, inletLength);
        var firstBranch = CreatePipe(2, firstBranchLength);
        var secondBranch = CreatePipe(3, secondBranchLength);
        graph.AddArc(inlet, producer.Id, junction.Id);
        graph.AddArc(firstBranch, junction.Id, firstConsumer.Id);
        graph.AddArc(secondBranch, junction.Id, secondConsumer.Id);

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 1 });

        // Все расходы находятся в ламинарной области, где Δp пропорционален Q.
        var resistancePerMeter = 128 * density * viscosity / (Math.PI * Math.Pow(diameter, 4));
        var expectedInletFlow = firstDemand + secondDemand;
        var expectedJunctionPressure = supplyPressure - resistancePerMeter * inletLength * expectedInletFlow;
        var expectedFirstPressure = expectedJunctionPressure - resistancePerMeter * firstBranchLength * firstDemand;
        var expectedSecondPressure = expectedJunctionPressure - resistancePerMeter * secondBranchLength * secondDemand;

        Assert.That(junction.BorderType, Is.EqualTo(NodeBorderType.StandardVolumetricFlowRate));
        Assert.That(junction.Flow, Is.EqualTo(new HydraulicFlow(0, 0)));
        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(expectedJunctionPressure).Within(1e-8));
        Assert.That(firstConsumer.CalcFlow.Pressure, Is.EqualTo(expectedFirstPressure).Within(1e-8));
        Assert.That(secondConsumer.CalcFlow.Pressure, Is.EqualTo(expectedSecondPressure).Within(1e-8));
        Assert.That(inlet.OutletFlow.StandardVolumetricFlowRate, Is.EqualTo(expectedInletFlow).Within(1e-12));
        Assert.That(firstBranch.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(firstDemand).Within(1e-12));
        Assert.That(secondBranch.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(secondDemand).Within(1e-12));
        Assert.That(junction.CalcFlow.StandardVolumetricFlowRate, Is.EqualTo(0).Within(1e-12));

        PipeModel CreatePipe(long id, double length) =>
            new(id, length, diameter, equivalentRoughness: 0.000125, elevationDifference: 0, density, viscosity)
            {
                InletFlow = new HydraulicFlow(supplyPressure, firstDemand),
                OutletFlow = new HydraulicFlow(supplyPressure, firstDemand)
            };
    }
}
