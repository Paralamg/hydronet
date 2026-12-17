using HydroNet.Fluids.Oil;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.HeatCapacity;
using NUnit.Framework;

namespace HydroNet.Fluids.Tests;

public class EnthalpyTests
{
    private static readonly OilPassport Oil = new(1, 1, 800, 101325, 1e9,
        new ViscosityData.Constant(20e-6), 2000, 260, 100);
    private static readonly OilPassport Craig = Oil with { Id = 2, Density = 900, HeatCapacity = null };
    private readonly ITemperatureMixingModel _model = new EnthalpyMixing();

    [Test]
    public void InvertHeat()
    {
        var mix = new OilMixture([(Oil, 0.5), (Craig with { HeatCapacity = 3000 }, 0.5)]);
        Assert.That(_model.Temperature(mix, 30000), Is.EqualTo(305.15).Within(1e-9));
        Assert.That(_model.SpecificEnthalpy(mix, 293.15), Is.Zero.Within(1e-10));
        Assert.That(_model.SpecificEnthalpy(mix, 305.15), Is.EqualTo(30000).Within(1e-9));
    }

    [TestCase(273.15, -36228.32364)]
    [TestCase(323.15, 57017.19546)]
    public void IntegratesCraigInKelvin(double t, double h)
    {
        var mix = new OilMixture([(Craig, 1)]);
        Assert.That(_model.SpecificEnthalpy(mix, t), Is.EqualTo(h).Within(1e-9));
        Assert.That(_model.Temperature(mix, h), Is.EqualTo(t).Within(1e-9));
    }

    [TestCase(273.15, -37171.24273)]
    [TestCase(323.15, 57762.896595)]
    public void WeightsConstantAndCraigByMass(double t, double h)
    {
        var mix = new OilMixture([(Oil, 0.25), (Craig, 0.75)]);
        Assert.That(_model.SpecificEnthalpy(mix, t), Is.EqualTo(h).Within(1e-9));
        Assert.That(_model.Temperature(mix, h), Is.EqualTo(t).Within(1e-9));
    }

    [TestCase(273.15)]
    [TestCase(323.15)]
    public void EnthalpyDerivativeMatchesHeatCapacity(double t)
    {
        var mix = new OilMixture([(Oil, 0.25), (Craig, 0.75)]);
        IOilHeatCapacityModel model = new OilHeatCapacity();
        var (a, b) = model.Coefficients(Craig);
        var capacity = 0.25 * 2000 + 0.75 * (a + b * t);
        const double step = 0.01;
        var derivative = (_model.SpecificEnthalpy(mix, t + step) -
                          _model.SpecificEnthalpy(mix, t - step)) / (2 * step);
        Assert.That(derivative, Is.EqualTo(capacity).Within(1e-8));
    }

    [Test]
    public void ResolvesSmallSlopeWithoutCancellation()
    {
        var mix = new OilMixture([(Oil, 1 - 1e-12), (Craig, 1e-12)]);
        Assert.That(_model.Temperature(mix, 20000), Is.EqualTo(303.15).Within(1e-9));
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsInvalidThermalParameters(double value)
    {
        var model = new OilHeatCapacity();
        Assert.Throws<ArgumentException>(() => model.Coefficients(Oil with { HeatCapacity = value }));
        Assert.Throws<ArgumentException>(() => model.Coefficients(Craig with { Density = value }));
        Assert.Throws<ArgumentException>(() => _model.SpecificEnthalpy(new OilMixture([(Oil, 1)]), value));
    }

    [TestCase(-600000)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsEnthalpyWithoutPhysicalTemperature(double h)
    {
        var mix = new OilMixture([(Oil, 1)]);
        Assert.Throws<ArgumentException>(() => _model.Temperature(mix, h));
    }

    [Test]
    public void RequiresPositiveHeatCapacity()
    {
        var model = new EnthalpyMixing(new DecreasingCapacity());
        var mix = new OilMixture([(Oil, 1)]);
        Assert.That(model.Temperature(mix, 0), Is.EqualTo(293.15).Within(1e-9));
        Assert.Throws<ArgumentException>(() => model.SpecificEnthalpy(mix, 300));
        Assert.Throws<ArgumentException>(() => model.Temperature(mix, 24));
    }

    private sealed class DecreasingCapacity : IOilHeatCapacityModel
    {
        public (double A, double B) Coefficients(OilPassport oil) => (300, -1);
    }
}
