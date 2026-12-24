using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Arcs;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class PumpRampTests
{
    private static readonly TestOil Oil = new(8e-7);

    private static PumpModel Pump(double frequency = 1) => new(1, [250, -0.01, -2e-6], frequency)
    {
        InletFlow = Oil.At(1e6, 200),
        OutletFlow = Oil.At(2e6, 200)
    };

    private static double[] Advance(PumpModel pump, int count, double timeStep = 1)
    {
        var frequencies = new double[count];
        for (var i = 0; i < count; i++)
        {
            ((ITimeDependentArc)pump).Advance(timeStep);
            frequencies[i] = pump.RelativeFrequency;
        }

        return frequencies;
    }

    [Test]
    public void StopRampIsLinear()
    {
        var pump = Pump();
        pump.Stop(10);
        Assert.That((pump.RelativeFrequency, pump.IsChanging), Is.EqualTo((1.0, true)));

        Assert.That(Advance(pump, 10),
            Is.EqualTo(new[] { 0.9, 0.8, 0.7, 0.6, 0.5, 0.4, 0.3, 0.2, 0.1, 0 }).Within(1e-12));
        Assert.That((pump.IsClosed, pump.IsChanging), Is.EqualTo((true, false)));
    }

    [Test]
    public void StartRampReachesTargetExactly()
    {
        var pump = Pump();
        pump.Stop(0);
        pump.Start(2.5, 0.9);

        var frequencies = Advance(pump, 4);

        Assert.That(frequencies[..2], Is.EqualTo(new[] { 0.36, 0.72 }).Within(1e-12));
        Assert.That(frequencies[2..], Is.EqualTo(new[] { 0.9, 0.9 }));
        Assert.That(pump.IsChanging, Is.False);
    }

    [Test]
    public void FrequencyDoesNotAccumulateRoundoff()
    {
        var pump = Pump();
        pump.Stop(10);

        Advance(pump, 30, 1.0 / 3);

        Assert.That((pump.IsClosed, pump.IsChanging), Is.EqualTo((true, false)));
    }

    [Test]
    public void ZeroDurationActsAtOnce()
    {
        var pump = Pump();

        pump.Stop(0);
        Assert.That((pump.RelativeFrequency, pump.IsClosed, pump.IsChanging), Is.EqualTo((0.0, true, false)));

        pump.Start(0, 1.05);
        Assert.That((pump.RelativeFrequency, pump.IsClosed, pump.IsChanging), Is.EqualTo((1.05, false, false)));
    }

    [Test]
    public void LowFrequencyIsStopped()
    {
        var pump = Pump();
        pump.Stop(100);
        Advance(pump, 1, 99.5);
        Assert.That((pump.RelativeFrequency, pump.IsClosed, pump.IsChanging), Is.EqualTo((0.0, true, true)));

        Assert.That(Pump(0.005).IsClosed, Is.True);
        Assert.That(Pump(0.01).IsClosed, Is.False);
        var set = Pump();
        set.RelativeFrequency = 0.005;
        Assert.That(set.RelativeFrequency, Is.Zero);
        set.RelativeFrequency = 0.01;
        Assert.That(set.IsClosed, Is.False);
        Assert.That(double.IsFinite(set.SolveHydraulic().Factor), Is.True);
    }

    [Test]
    public void NewCommandStartsFromCurrentFrequency()
    {
        var pump = Pump();
        pump.Stop(10);
        Advance(pump, 4);

        pump.Start(6);

        Assert.That(Advance(pump, 3)[^1], Is.EqualTo(0.8).Within(1e-12));
    }

    [Test]
    public void SetterCancelsRamp()
    {
        var pump = Pump();
        pump.Stop(10);
        Advance(pump, 4);

        pump.RelativeFrequency = 0.95;

        Assert.That(Advance(pump, 1), Is.EqualTo(new[] { 0.95 }));
        Assert.That(pump.IsChanging, Is.False);
    }

    [Test]
    public void StoppedPumpHasNoLaw()
    {
        var pump = Pump();
        pump.Stop(0);
        Assert.Throws<InvalidOperationException>(() => pump.SolveHydraulic());

        pump.Start(0);

        Assert.That(pump.SolveHydraulic(), Is.EqualTo(Pump().SolveHydraulic()));
    }

    [Test]
    public void SavedStateIncludesRamp()
    {
        var pump = Pump();
        pump.Stop(10);
        Advance(pump, 4);
        var control = pump.Control;
        var law = pump.SolveHydraulic();
        ITimeDependentArc timed = pump;

        timed.SaveTimeState();
        Advance(pump, 2);
        pump.Start(3, 1.05);
        timed.RestoreTimeState();

        Assert.That(pump.Control, Is.EqualTo(control));
        Assert.That(pump.SolveHydraulic(), Is.EqualTo(law));
        Assert.That(Advance(pump, 1)[0], Is.EqualTo(0.5).Within(1e-12));
    }

    [Test]
    public void InvalidRampKeepsControl()
    {
        var pump = Pump();
        pump.Stop(10);
        Advance(pump, 4);
        var control = pump.Control;

        foreach (var duration in new[] { -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Catch<ArgumentException>(() => pump.Stop(duration));
            Assert.Catch<ArgumentException>(() => pump.Start(duration));
        }
        foreach (var frequency in new[] { 0, 0.005, double.NaN, double.PositiveInfinity })
            Assert.Catch<ArgumentException>(() => pump.Start(1, frequency));

        Assert.That(pump.Control, Is.EqualTo(control));
    }
}
