using HydroNet.Fluids.Oil;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.Density;
using HydroNet.Fluids.Oil.Viscosity;
using NUnit.Framework;

namespace HydroNet.Fluids.Tests;

public class ViscosityCurveTests
{
    private static readonly OilPassport Oil = new(1, 1, 800, 101325, 1e9,
        new ViscosityData.Constant(20e-6), null, 260, 100);
    private static readonly ViscosityData.Table Table = new(Vogel(273.15), Vogel(293.15), Vogel(323.15));
    private readonly IOilDensityModel _density = new LinearDensity();
    private readonly IOilViscosityModel _curve = new ViscosityCurve();

    private static double Vogel(double t) => 1e-6 * Math.Exp(93.15 * Math.Log(20) / (t - 200));

    [Test]
    public void RecoverTable()
    {
        var oil = Oil with { Viscosity = Table };
        Assert.That(_curve.Evaluate(oil, 101325, 293.15).Value, Is.EqualTo(20e-6).Within(1e-14));
        foreach (var t in new[] { 273.15, 308.15, 323.15 })
            Assert.That(_curve.Evaluate(oil, 101325, t).Value, Is.EqualTo(Vogel(t)).Within(1e-14));

        const double p = 1101325, step = 100;
        var value = _curve.Evaluate(oil, p, 308.15);
        var fd = (_curve.Evaluate(oil, p + step, 308.15).Value -
                  _curve.Evaluate(oil, p - step, 308.15).Value) / (2 * step);
        Assert.That(value.Dp, Is.Zero);
        Assert.That(value.Dp, Is.EqualTo(fd));
    }

    [Test]
    public void PressureDerivativeMatchesCentralDifference()
    {
        const double p = 1101325, step = 100;
        var density = _density.Evaluate(Oil, p, 293.15);
        var fd = (_density.Evaluate(Oil, p + step, 293.15).Value -
                  _density.Evaluate(Oil, p - step, 293.15).Value) / (2 * step);
        Assert.That(density.Value, Is.EqualTo(800.8).Within(1e-10));
        Assert.That(density.Dp, Is.EqualTo(8e-7).Within(1e-18));
        Assert.That(density.Dp, Is.EqualTo(fd).Within(1e-14));
        Assert.That(_density.Evaluate(Oil with { BulkModulus = null }, p, 323.15), Is.EqualTo((800d, 0d)));
    }

    [Test]
    public void ConstantAndTwoPointCurve()
    {
        Assert.That(_curve.Evaluate(Oil, 101325, 310), Is.EqualTo((20e-6, 0d)));
        var oil = Oil with { Viscosity = ViscosityCurve.FromPoints(280, 40e-6, 320, 10e-6) };
        Assert.That(_curve.Evaluate(oil, 101325, 280).Value, Is.EqualTo(40e-6).Within(1e-14));
        Assert.That(_curve.Evaluate(oil, 101325, 300).Value, Is.EqualTo(20e-6).Within(1e-14));
        Assert.That(_curve.Evaluate(oil, 101325, 320).Value, Is.EqualTo(10e-6).Within(1e-14));
    }

    [Test]
    public void NearlyConstantTableUsesFirstValueWithinTolerance()
    {
        var flat = new ViscosityData.Table(1.00009e-5, 1.00005e-5, 1e-5);
        var sloped = flat with { Nu0 = 1.00012e-5 };
        Assert.That(_curve.Evaluate(Oil with { Viscosity = flat }, 101325, 323.15).Value, Is.EqualTo(flat.Nu0));
        Assert.That(_curve.Evaluate(Oil with { Viscosity = sloped }, 101325, 323.15).Value,
            Is.EqualTo(sloped.Nu50).Within(1e-14));
    }

    [TestCase(0.99989, false)]
    [TestCase(0.99991, true)]
    [TestCase(1.00009, true)]
    [TestCase(1.00011, false)]
    public void NearlyExponentialTableUsesSlopeTolerance(double ratio, bool exponential)
    {
        const double nu20 = 20e-6;
        var table = new ViscosityData.Table(nu20 * Math.Exp(0.4 * ratio), nu20, nu20 * Math.Exp(-0.6));
        var expected = exponential ? nu20 * Math.Exp(-0.6 * ratio) : table.Nu50;
        Assert.That(_curve.Evaluate(Oil with { Viscosity = table }, 101325, 323.15).Value,
            Is.EqualTo(expected).Within(1e-14));
    }

    [TestCase(20e-6 * (1 + 1e-12), 10e-6, 324)]
    [TestCase(40e-6, 20e-6 * (1 - 2e-16), 273)]
    public void RecoversEndpointsWithPoleNearTable(double nu0, double nu50, double beyondPole)
    {
        var oil = Oil with { Viscosity = new ViscosityData.Table(nu0, 20e-6, nu50) };
        Assert.That(_curve.Evaluate(oil, 101325, 273.15).Value, Is.EqualTo(nu0).Within(1e-18));
        Assert.That(_curve.Evaluate(oil, 101325, 323.15).Value, Is.EqualTo(nu50).Within(1e-18));
        Assert.Throws<ArgumentException>(() => _curve.Evaluate(oil, 101325, beyondPole));
    }

    [Test]
    public void AdaptScalesAllNodesWithoutChangingOriginal()
    {
        var original = Table with { };
        var adjusted = ViscosityCurve.Adapt(Table, 308.15, 1.5 * Vogel(308.15));
        Assert.That(adjusted.Nu0, Is.EqualTo(1.5 * Table.Nu0).Within(1e-14));
        Assert.That(adjusted.Nu20, Is.EqualTo(1.5 * Table.Nu20).Within(1e-14));
        Assert.That(adjusted.Nu50, Is.EqualTo(1.5 * Table.Nu50).Within(1e-14));
        Assert.That(Table, Is.EqualTo(original));
    }

    [TestCase(0, 10, 5)]
    [TestCase(20, -1, 5)]
    [TestCase(20, 10, double.NaN)]
    [TestCase(20, 10, 10)]
    [TestCase(20, 20, 10)]
    [TestCase(20, 25, 10)]
    [TestCase(5, 10, 20)]
    public void RejectsInvalidTable(double nu0, double nu20, double nu50)
    {
        var oil = Oil with { Viscosity = new ViscosityData.Table(nu0, nu20, nu50) };
        Assert.Throws<ArgumentException>(() => _curve.Evaluate(oil, 101325, 293.15));
    }

    [Test]
    public void RejectsPoleAndInvalidMeasurements()
    {
        Assert.Throws<ArgumentException>(() => _curve.Evaluate(Oil with { Viscosity = Table }, 101325, 200));
        Assert.Throws<ArgumentException>(() => ViscosityCurve.Adapt(Table, 195, 1e-5));
        Assert.Throws<ArgumentException>(() => ViscosityCurve.Adapt(Table, 295, 0));
        Assert.Throws<ArgumentException>(() => ViscosityCurve.FromPoints(280, 1e-5, 280, 2e-5));
        Assert.Throws<ArgumentException>(() => ViscosityCurve.FromPoints(280, 1e-5, 300, -1e-5));
    }

    [Test]
    public void RejectsNonphysicalDensityAndViscosity()
    {
        Assert.Throws<ArgumentException>(() => _density.Evaluate(Oil with { BulkModulus = 0 }, 101325, 300));
        Assert.Throws<ArgumentException>(() => _density.Evaluate(Oil with { BulkModulus = 1 }, 101320, 300));
        var oil = Oil with { Viscosity = new ViscosityData.Exponential(295, 1e-5, -0.02) };
        Assert.Throws<ArgumentException>(() => _curve.Evaluate(oil, 101325, 300));
        Assert.Throws<ArgumentException>(() => _curve.Evaluate(Oil, 101325, double.NaN));
    }
}
