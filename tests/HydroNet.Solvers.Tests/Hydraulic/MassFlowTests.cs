using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class MassFlowTests
{
    private const double Pin = 1e6, Nu = 1e-4, D = 0.1, Length = 100;
    private static readonly OilPassport Oil = new(1, 1, 850, Pin, null,
        new ViscosityData.Constant(Nu), 2000, 260, 100);
    private static readonly OilPassport Other = Oil with { Id = 2, BulkModulus = 1e9 };
    private static readonly OilPropertiesModel Properties = new([Oil, Other]);
    private static readonly OilMixture Mix = new([(Oil, 1)]);

    [Test]
    public void LaminarMassBalance()
    {
        const double g = 1;
        var outlet = ConsumerModel.FromMassFlowRate(2, g);
        var (graph, pipe) = Connect(outlet);

        new HydraulicSolver().Solve(graph);

        Assert.That(outlet.CalcFlow.Pressure,
            Is.EqualTo(Pin - 128 * Nu * Length * g / (Math.PI * Math.Pow(D, 4))).Within(1e-3));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(g).Within(1e-8));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(pipe.InletFlow.MassFlowRate));
        Assert.That(outlet.CalcFlow.MassFlowRate, Is.EqualTo(-g));
        Assert.That(outlet.CalcFlow.Mixture, Is.SameAs(Mix));
        Assert.That(outlet.CalcFlow.Temperature, Is.EqualTo(300));
        Assert.That(outlet.CalcFlow.State.Density, Is.EqualTo(850).Within(1e-9));
        Assert.That(pipe.GetOutletTemperature(300), Is.EqualTo(300));
        Assert.That(pipe.GetOutletMixture(Mix), Is.SameAs(Mix));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void FixedPressuresPublishExternalMassInGeometricDirection(double g)
    {
        var outlet = ConsumerModel.FromPressure(2, Pin - 128 * Nu * Length * g / (Math.PI * Math.Pow(D, 4)));
        var (graph, pipe) = Connect(outlet);
        pipe.OutletFlow = new Flow(Pin, 0, 300, new OilMixture([(Oil, 1)])).Bind(Properties);

        new HydraulicSolver().Solve(graph);

        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(g).Within(1e-8));
        Assert.That(outlet.CalcFlow.MassFlowRate, Is.EqualTo(-pipe.InletFlow.MassFlowRate));
        Assert.That(graph.GetNode(1).Model!.CalcFlow.MassFlowRate, Is.EqualTo(pipe.InletFlow.MassFlowRate));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RejectsDifferentConditionsBeforeChangingArc(bool differentTemperature)
    {
        var (graph, pipe) = Connect(ConsumerModel.FromMassFlowRate(2, 1));
        pipe.OutletFlow = differentTemperature
            ? pipe.OutletFlow with { Temperature = 301 }
            : pipe.OutletFlow with { Mixture = new OilMixture([(Other, 1)]) };
        var before = pipe.InletFlow;

        Assert.That(() => new HydraulicSolver().Solve(graph), Throws.ArgumentException.With.Message.Contains("713"));
        Assert.That(pipe.InletFlow, Is.EqualTo(before));
        Assert.That(pipe.InletFlow.PropertiesModel, Is.SameAs(before.PropertiesModel));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RejectsConflictingPassportBeforeChangingArc(bool separateCatalog)
    {
        var (graph, pipe) = Connect(ConsumerModel.FromMassFlowRate(2, 1));
        var conflict = Oil with { Density = 900 };
        var outlet = pipe.OutletFlow with { Mixture = new OilMixture([(conflict, 1)]) };
        pipe.OutletFlow = separateCatalog ? outlet.Bind(new OilPropertiesModel([conflict])) : outlet;
        var before = pipe.InletFlow;

        Assert.That(() => new HydraulicSolver().Solve(graph), Throws.ArgumentException.With.Message.Contains("713"));
        Assert.That(pipe.InletFlow, Is.EqualTo(before));
        Assert.That(pipe.InletFlow.PropertiesModel, Is.SameAs(before.PropertiesModel));
    }

    [Test]
    public void FailureRestoresBoundFlows()
    {
        var outlet = ConsumerModel.FromMassFlowRate(2, 1e5);
        var (graph, pipe) = Connect(outlet);
        var before = (outlet.CalcFlow, pipe.InletFlow, pipe.OutletFlow);

        Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That((outlet.CalcFlow, pipe.InletFlow, pipe.OutletFlow), Is.EqualTo(before));
        Assert.That(pipe.InletFlow.State.Density, Is.EqualTo(850).Within(1e-9));
    }

    [Test]
    public void EachOwnerAndChangedInputGetsIndependentState()
    {
        var flow = new Flow(Pin, 1, 300, Mix);
        Assert.Throws<InvalidOperationException>(() => _ = flow.State);
        var bound = flow.Bind(Properties);
        var pipe = new PipeModel(713, Length, D, 0, 0) { InletFlow = bound, OutletFlow = bound };
        Assert.That(pipe.InletFlow.State, Is.Not.SameAs(pipe.OutletFlow.State));
        Assert.That(bound.State, Is.Not.SameAs(pipe.InletFlow.State));
        var state = bound.State;
        var compressible = bound with { Mixture = new OilMixture([(Other, 1)]) };
        var higher = compressible with { Pressure = Pin * 2 };
        var warmer = bound with { Temperature = 301 };

        Assert.That(higher.State.Density, Is.EqualTo(850.85).Within(1e-9));
        Assert.That(compressible.StateAt(2 * Pin).Density, Is.EqualTo(850.85).Within(1e-9));
        Assert.That(compressible.State.Density, Is.EqualTo(850).Within(1e-9));
        Assert.That(warmer.State.SpecificEnthalpy - state.SpecificEnthalpy, Is.EqualTo(2000).Within(1e-9));
        Assert.That(bound.State.Density, Is.EqualTo(state.Density));
    }

    [Test]
    public void PumpUsesWorkingDensityAtMeanPressureForSwitching()
    {
        var mixture = new OilMixture([(Other, 1)]);
        var pump = new PumpModel(1, [100, -1], relativeFrequency: 0.8, switchingFlowRate: 0.01,
            alternativeHeadCharacteristic: [100, -2]);
        pump.InletFlow = new Flow(Pin, 7, 300, mixture).Bind(Properties);
        pump.OutletFlow = pump.InletFlow;
        Assert.That(pump.SolveHydraulic().FlowRateDerivative, Is.EqualTo(-2 * 9.81 * 0.8 * 3600).Within(1e-9));
        pump.OutletFlow = pump.OutletFlow with { Pressure = 201e6 };
        Assert.That(pump.SolveHydraulic().FlowRateDerivative, Is.EqualTo(-9.81 * 0.8 * 3600).Within(1e-9));
    }

    private static (Graph, PipeModel) Connect(ConsumerModel outlet)
    {
        var inlet = ProducerModel.FromPressure(1, Pin, Mix, 300);
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        var pipe = new PipeModel(713, Length, D, 0, 0);
        graph.AddArc(pipe, 1, 2);
        inlet.CalcFlow = inlet.Flow.Bind(Properties);
        outlet.CalcFlow = new Flow(Pin, outlet.Flow.MassFlowRate, 300, Mix).Bind(Properties);
        pipe.InletFlow = inlet.CalcFlow;
        pipe.OutletFlow = inlet.CalcFlow;
        return (graph, pipe);
    }
}
