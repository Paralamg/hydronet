using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.Density;
using HydroNet.Fluids.Oil.HeatCapacity;
using HydroNet.Fluids.Oil.Mixing;
using HydroNet.Fluids.Oil.Viscosity;
using NUnit.Framework;

namespace HydroNet.Fluids.Tests;

public class OilStateTests
{
    private static readonly OilPassport Light = new(1, 1, 800, 101325, 1e9,
        new ViscosityData.Constant(1e-6), 2000, 260, 100);
    private static readonly OilPassport Heavy = new(2, 1, 900, 101325, 2e9,
        new ViscosityData.Constant(8e-6), 3000, 260, 100);
    private static readonly OilMixture Mix = new([(Light, 8d / 17), (Heavy, 9d / 17)]);

    [Test]
    public void OnlyDefaultStrategiesEnableBatchOptimizationsAutomatically()
    {
        var standard = new OilPropertiesModel([Light]);
        var custom = new OilPropertiesModel([Light], new OilMixing(), new OilHeatCapacity());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(standard.SupportsConcurrentEvaluation, Is.True);
            Assert.That(standard.CanCacheSpecificEnthalpy, Is.True);
            Assert.That(custom.SupportsConcurrentEvaluation, Is.False);
            Assert.That(custom.CanCacheSpecificEnthalpy, Is.False);
        }
    }

    [Test]
    public void PureOilPreservesExactDensityAndPressureDerivative()
    {
        var oil = Light with { Density = 850 };
        var model = new OilPropertiesModel([oil]);
        var state = model.CreateState(new OilMixture([(oil, 1)]), oil.ReferencePressure, 300);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(state.Density, Is.EqualTo(850));
            Assert.That(state.DensityPressureDerivative, Is.EqualTo(850 / 1e9));
        }
    }

    [Test]
    public void IncludesPressureDependenceOfComponentViscosity()
    {
        var mix = new OilMixture([(Light with { BulkModulus = null }, 8d / 17),
            (Heavy with { BulkModulus = null }, 9d / 17)]);
        IOilMixingModel model = new OilMixing(new LinearDensity(), new PressureViscosity());
        var (nu, dp) = model.Evaluate(mix, 1e6, 300, true);
        Assert.That(nu, Is.EqualTo(3.375e-6).Within(1e-18));
        Assert.That(dp, Is.EqualTo(3.375e-12).Within(1e-24));
    }

    [Test]
    public void RejectsOverflowInDynamicViscosity()
    {
        var oil = Light with { Viscosity = new ViscosityData.Constant(double.MaxValue) };
        var model = new OilPropertiesModel([oil]);
        var state = model.CreateState(new OilMixture([(oil, 1)]), 101325, 293.15);
        Assert.Throws<ArgumentException>(() => _ = state.DynamicViscosity);
    }

    [Test]
    public void PressureChangesViscosity()
    {
        IFluidPropertiesModel model = new OilPropertiesModel([Light, Heavy]);
        const double p = 1e6, step = 100;
        var state = model.CreateState(Mix, p, 293.15);
        var plus = model.CreateState(Mix, p + step, 293.15);
        var minus = model.CreateState(Mix, p - step, 293.15);
        var fd = (plus.KinematicViscosity - minus.KinematicViscosity) / (2 * step);
        var densityFd = (plus.Density - minus.Density) / (2 * step);

        Assert.That(fd, Is.Not.Zero);
        Assert.That(state.KinematicViscosityPressureDerivative, Is.EqualTo(fd).Within(Math.Abs(fd) * 1e-5));
        Assert.That(state.DensityPressureDerivative, Is.EqualTo(densityFd).Within(Math.Abs(densityFd) * 1e-5));
    }

    [Test]
    public void UsesVolumeFractionsForViscosityAndMassFractionsForHeat()
    {
        var model = new OilPropertiesModel([Light, Heavy]);
        var mix = model.CreateMixture(Mix.Fractions);
        var state = model.CreateState(mix, 101325, 310.15);

        Assert.That(state.Density, Is.EqualTo(850).Within(1e-10));
        Assert.That(state.StandardDensity, Is.EqualTo(850).Within(1e-10));
        Assert.That(state.KinematicViscosity, Is.EqualTo(3.375e-6).Within(1e-18));
        Assert.That(state.DynamicViscosity, Is.EqualTo(0.00286875).Within(1e-15));
        Assert.That(state.HeatCapacity, Is.EqualTo(43000d / 17).Within(1e-10));
        Assert.That(state.SpecificEnthalpy, Is.EqualTo(43000).Within(1e-9));
        Assert.That(model.Temperature(mix, 43000), Is.EqualTo(310.15).Within(1e-10));
    }

    [Test]
    public void StandardDensityUsesCommonConditions()
    {
        var oil = Light with { ReferencePressure = 1101325 };
        var model = new OilPropertiesModel([oil]);
        var state = model.CreateState(new OilMixture([(oil, 1)]), 1101325, 310);
        Assert.That(state.StandardDensity, Is.EqualTo(799.2).Within(1e-10));
        Assert.That(state.Density, Is.EqualTo(800).Within(1e-10));
        Assert.That(state.KinematicViscosityPressureDerivative, Is.Zero);
    }

    [Test]
    public void StandardDensityUsesStandardTemperatureAtStandardPressure()
    {
        var model = new OilPropertiesModel([Light], new TemperatureDensity(),
            new ViscosityCurve(), new OilHeatCapacity());
        var state = model.CreateState(new OilMixture([(Light, 1)]), 101325, 310.15);
        Assert.That(state.Density, Is.EqualTo(783).Within(1e-10));
        Assert.That(state.StandardDensity, Is.EqualTo(800).Within(1e-10));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CachesDependenciesOnlyWithinOneState(bool densityFirst)
    {
        var calls = new CountingStrategies();
        var model = new OilPropertiesModel([Light, Heavy], calls, calls, calls);
        var state = model.CreateState(Mix, 1e6, 310.15);
        var other = model.CreateState(Mix, 1e6, 310.15);
        Assert.That(calls.DensityCalls, Is.Zero);
        Assert.That(calls.ViscosityCalls, Is.Zero);
        if (densityFirst)
        {
            Assert.That(state.Density, Is.GreaterThan(850));
            Assert.That(calls.ViscosityCalls, Is.Zero);
        }

        Assert.That(state.KinematicViscosityPressureDerivative, Is.Positive);
        Assert.That(state.DensityPressureDerivative, Is.Positive);
        Assert.That(state.DynamicViscosity, Is.EqualTo(state.Density * state.KinematicViscosity));
        Assert.That(calls.DensityCalls, Is.EqualTo(2));
        Assert.That(calls.ViscosityCalls, Is.EqualTo(2));
        Assert.That(calls.HeatCalls, Is.Zero);
        Assert.That(state.StandardDensity, Is.EqualTo(850).Within(1e-10));
        Assert.That(state.StandardDensity, Is.LessThan(state.Density));
        Assert.That(calls.DensityCalls, Is.EqualTo(4));
        Assert.That(state.SpecificEnthalpy, Is.EqualTo(43000).Within(1e-9));
        Assert.That(state.HeatCapacity, Is.EqualTo(43000d / 17).Within(1e-10));
        Assert.That(calls.HeatCalls, Is.EqualTo(2));

        Assert.That(other.DynamicViscosity, Is.EqualTo(state.DynamicViscosity));
        Assert.That(other.HeatCapacity, Is.EqualTo(state.HeatCapacity));
        Assert.That(calls.DensityCalls, Is.EqualTo(6));
        Assert.That(calls.ViscosityCalls, Is.EqualTo(4));
        Assert.That(calls.HeatCalls, Is.EqualTo(4));
    }

    [Test]
    public void CatalogIsASnapshotAndValidatesPassportsBeforeUsingFractions()
    {
        var conflicting = Light with { Density = 810 };
        Assert.Throws<ArgumentException>(() => new OilPropertiesModel([Light, conflicting]));
        OilPassport[] catalog = [Light, Light with { }];
        var model = new OilPropertiesModel(catalog);
        catalog[0] = conflicting;
        var original = model.CreateMixture(new Dictionary<long, double> { [Light.Id] = 1 });
        Assert.That(model.CreateState(original, 101325, 300).Density, Is.EqualTo(800).Within(1e-10));
        Assert.Throws<ArgumentException>(() => model.CreateMixture(Mix.Fractions));
        Assert.Throws<ArgumentException>(() => model.Validate(Mix));
        var wrong = new OilMixture([(conflicting, 1)]);
        Assert.Throws<ArgumentException>(() => model.Validate(wrong));
        Assert.Throws<ArgumentException>(() => model.CreateState(wrong, 101325, 300));
        Assert.Throws<ArgumentException>(() => model.Temperature(wrong, 0));
    }

    [TestCase(0)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsInvalidConditionsBeforePropertyAccess(double value)
    {
        var model = new OilPropertiesModel([Light, Heavy]);
        Assert.Throws<ArgumentException>(() => model.CreateState(Mix, value, 300));
        Assert.Throws<ArgumentException>(() => model.CreateState(Mix, 101325, value));
    }

    private sealed class TemperatureDensity : IOilDensityModel
    {
        public (double Value, double Dp) Evaluate(OilPassport oil, double p, double t)
            => (oil.Density - (t - 293.15), 0);
    }

    private sealed class PressureViscosity : IOilViscosityModel
    {
        public (double Value, double Dp) Evaluate(OilPassport oil, double p, double t)
        {
            var dp = ((ViscosityData.Constant)oil.Viscosity).Nu / 1e6;
            return (p * dp, dp);
        }
    }

    private sealed class CountingStrategies : IOilDensityModel, IOilViscosityModel, IOilHeatCapacityModel
    {
        public int DensityCalls { get; private set; }
        public int ViscosityCalls { get; private set; }
        public int HeatCalls { get; private set; }

        (double Value, double Dp) IOilDensityModel.Evaluate(OilPassport oil, double p, double t)
        {
            DensityCalls++;
            return new LinearDensity().Evaluate(oil, p, t);
        }

        (double Value, double Dp) IOilViscosityModel.Evaluate(OilPassport oil, double p, double t)
        {
            ViscosityCalls++;
            return new ViscosityCurve().Evaluate(oil, p, t);
        }

        public (double A, double B) Coefficients(OilPassport oil)
        {
            HeatCalls++;
            return new OilHeatCapacity().Coefficients(oil);
        }
    }
}
