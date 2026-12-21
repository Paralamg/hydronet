using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class HydraulicContractTests
{
    [Test]
    public void ExposeHydraulics()
    {
        Assert.That(typeof(IHydraulicSolver).GetMethod(nameof(IHydraulicSolver.SolveHydraulic))!.ReturnType,
            Is.EqualTo(typeof(ArcParameters)));
    }

    [Test]
    public void PreserveHydraulicDefaults()
    {
        var options = new HydraulicOptions();

        Assert.That(options.MaxIterations, Is.EqualTo(50));
        Assert.That(options.PressureAccuracy, Is.EqualTo(1e-3));
        Assert.That(options.FlowRateAccuracy, Is.EqualTo(1e-8));
        Assert.That(options.RelativeAccuracy, Is.EqualTo(1e-9));
    }

    [Test]
    public void HydraulicInterfacePreservesLinearArcResidual()
    {
        var graph = new Graph();
        graph.AddNode(new PressureNode(1, 110));
        graph.AddNode(new PressureNode(2, 100));
        var arc = new LinearArcModel(new(110, 2), new(100, 2));
        graph.AddArc(arc, 1, 2);
        IHydraulicSolver equation = arc;

        Assert.That(equation.SolveHydraulic(), Is.EqualTo(new ArcParameters(6, 1, -1, -2)));

        new HydraulicSolver().Solve(graph);

        Assert.That(equation.SolveHydraulic().Factor, Is.Zero);
        Assert.That(arc.InletFlow.MassFlowRate, Is.EqualTo(5));
    }

    private sealed class PressureNode(long id, double pressure) : INodeModel
    {
        public long Id { get; } = id;
        public bool IsProducer => false;
        public NodeBorderType BorderType => NodeBorderType.Pressure;
        public Flow Flow { get; } = new(pressure, 0);
        public Flow CalcFlow { get; set; }
    }

    private sealed class LinearArcModel(Flow inletFlow, Flow outletFlow) : IArcModel, IHydraulicSolver
    {
        public long Id => 3;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public Flow InletFlow { get; set; } = inletFlow;
        public Flow OutletFlow { get; set; } = outletFlow;

        public ArcParameters SolveHydraulic() =>
            new(InletFlow.Pressure - OutletFlow.Pressure - 2 * InletFlow.MassFlowRate, 1, -1, -2);
    }
}
