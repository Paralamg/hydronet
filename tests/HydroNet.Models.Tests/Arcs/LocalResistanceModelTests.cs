using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Arcs;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class LocalResistanceModelTests
{
    private static readonly TestOil Oil = new(8e-7);

    [Test]
    public void ResistanceChangesResidual()
    {
        const double pressure = 300_000;
        var flow = 850 * 0.02;
        var changed = new LocalResistanceModel(1, diameter: 0.2, resistanceCoefficient: 0.03)
        {
            InletFlow = Oil.At(pressure, flow),
            OutletFlow = Oil.At(pressure - 1000, flow)
        };
        var fresh = new LocalResistanceModel(2, diameter: 0.2, resistanceCoefficient: 0.5)
        {
            InletFlow = changed.InletFlow,
            OutletFlow = changed.OutletFlow
        };

        changed.ResistanceCoefficient = 0.5;

        Assert.That(changed.ResistanceCoefficient, Is.EqualTo(0.5));
        Assert.That(changed.SolveHydraulic(), Is.EqualTo(fresh.SolveHydraulic()));
        Assert.Catch<ArgumentException>(() => changed.ResistanceCoefficient = 0);
        Assert.Catch<ArgumentException>(() => changed.ResistanceCoefficient = double.NaN);
        Assert.That(changed.ResistanceCoefficient, Is.EqualTo(0.5));
    }

    [TestCase(20)]
    [TestCase(-20)]
    [TestCase(0)]
    public void MatchesOpenValve(double flow)
    {
        var resistance = new LocalResistanceModel(1, 0.2, 0.15)
        {
            InletFlow = Oil.At(300_000, flow),
            OutletFlow = Oil.At(299_000, flow)
        };
        var valve = new ValveModel(1, 0.2, 0.15)
        {
            InletFlow = resistance.InletFlow,
            OutletFlow = resistance.OutletFlow
        };

        Assert.That(resistance.SolveHydraulic(), Is.EqualTo(valve.SolveHydraulic()));
    }

    [Test]
    public void CannotBeClosed() =>
        Assert.That(new LocalResistanceModel(1, 0.2, 0.15), Is.Not.InstanceOf<IClosableArc>());
}
