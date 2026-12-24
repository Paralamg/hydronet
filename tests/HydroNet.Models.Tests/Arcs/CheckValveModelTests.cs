using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Arcs;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class CheckValveModelTests
{
    private const double Diameter = 0.5, Resistance = 3;
    private static readonly TestOil Oil = new(8e-7);

    [Test]
    public void NewValveIsOpen() =>
        Assert.That(new CheckValveModel(1, Diameter, Resistance).IsClosed, Is.False);

    [TestCase(100)]
    [TestCase(0)]
    [TestCase(-100)]
    public void OpenValveMatchesLocalResistance(double flow)
    {
        var (valve, resistance) = Pair(flow);

        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(Resistance));
        Assert.That(valve.SolveHydraulic(), Is.EqualTo(resistance.SolveHydraulic()));
    }

    [Test]
    public void ClosedValveHasNoLaw()
    {
        var (valve, resistance) = Pair(100);
        ICheckValveArc control = valve;

        control.SetClosed(true);

        Assert.That(valve.IsClosed, Is.True);
        Assert.Throws<InvalidOperationException>(() => valve.SolveHydraulic());

        control.SetClosed(false);

        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.SolveHydraulic(), Is.EqualTo(resistance.SolveHydraulic()));
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void InvalidParametersAreRejected(double value)
    {
        Assert.Catch<ArgumentException>(() => _ = new CheckValveModel(1, value, Resistance));
        Assert.Catch<ArgumentException>(() => _ = new CheckValveModel(1, Diameter, value));
    }

    private static (CheckValveModel, LocalResistanceModel) Pair(double flow)
    {
        var (inlet, outlet) = (Oil.At(300_000, flow), Oil.At(299_000, flow));
        return (new CheckValveModel(1, Diameter, Resistance) { InletFlow = inlet, OutletFlow = outlet },
            new LocalResistanceModel(1, Diameter, Resistance) { InletFlow = inlet, OutletFlow = outlet });
    }
}
