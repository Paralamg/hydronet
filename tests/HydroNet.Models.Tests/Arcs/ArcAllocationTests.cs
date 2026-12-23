using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Laws;
using HydroNet.Models.Pipes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class ArcAllocationTests
{
    private const double Floor = 1e4;
    private static readonly double[] Head = [120, -0.01, -0.00001];
    private static readonly OilPassport Passport = new(1, 1, 850, 101325, 1e9,
        new ViscosityData.Constant(1e-5), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Passport]);
    private static readonly OilMixture Mixture = new([(Passport, 1)]);

    [Test]
    public void ValveLawAllocatesNothingForPureOil() =>
        AssertNoAllocations(Bind(new ValveModel(1, 0.5, 10), 2e6, 1.9e6).SolveHydraulic);

    [Test]
    public void PumpLawAllocatesNothingForPureOil() =>
        AssertNoAllocations(Bind(new PumpModel(1, Head), 1e6, 2e6).SolveHydraulic);

    [Test]
    public void PipeLawAllocatesNothingForPureOil()
    {
        var pipe = Bind(new PipeModel(1, 1000, 0.5, 1e-4, 10), 2e6, 1.9e6);
        AssertNoAllocations(() => pipe.SolveSegment(0, 2e6, 1.9e6, 100));
    }

    [TestCase(-1e5)]
    [TestCase(5e3)]
    public void BelowPropertyFloorPropertiesAreFrozen(double pressure)
    {
        var oil = Properties.EvaluateProperties(Mixture, Floor, 300);
        var valve = Bind(new ValveModel(1, 0.5, 10), pressure, pressure);
        var pump = Bind(new PumpModel(2, Head), pressure, pressure);
        var pipe = Bind(new PipeModel(3, 1000, 0.5, 1e-4, 10), pressure, pressure);

        AssertFrozen(valve.SolveHydraulic(), MassFlowLaws.Valve(0, 100, oil.Density, 0.5, 10));
        AssertFrozen(pump.SolveHydraulic(), MassFlowLaws.Pump(0, 100, oil.Density, 1, Head));
        AssertFrozen(pipe.SolveSegment(0, pressure, pressure, 100),
            MassFlowLaws.Pipe(0, 100, oil, 0.5, 1000, 1e-4, 10, 1));

        static void AssertFrozen(ArcParameters actual, ArcParameters atFloor)
        {
            Assert.That(actual.Factor, Is.EqualTo(atFloor.Factor));
            Assert.That(actual.FlowRateDerivative, Is.EqualTo(atFloor.FlowRateDerivative));
            Assert.That(actual.InletPressureDerivative, Is.EqualTo(1));
            Assert.That(actual.OutletPressureDerivative, Is.EqualTo(-1));
        }
    }

    private static TArc Bind<TArc>(TArc arc, double inlet, double outlet) where TArc : ArcModel
    {
        arc.InletFlow = new Flow(inlet, 100, 300, Mixture).Bind(Properties);
        arc.OutletFlow = new Flow(outlet, 100, 300, Mixture).Bind(Properties);
        return arc;
    }

    private static void AssertNoAllocations(Func<ArcParameters> law)
    {
        law();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            law();
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
