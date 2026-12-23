using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.Density;
using HydroNet.Fluids.Oil.HeatCapacity;
using NUnit.Framework;

namespace HydroNet.Fluids.Tests;

public class OilEvaluationTests
{
    private static readonly OilPassport Light = new(1, 1, 800, 101325, 1e9,
        new ViscosityData.Constant(1e-6), 2000, 260, 100);
    private static readonly OilPassport Heavy = new(2, 1, 900, 101325, 2e9,
        new ViscosityData.Constant(8e-6), 3000, 260, 100);
    private static readonly OilMixture Pure = new([(Light, 1)]);
    private static readonly OilMixture Mix = new([(Light, 8d / 17), (Heavy, 9d / 17)]);

    [Test]
    public void EvaluationMatchesStateBitwise([Values] bool pure, [Values(1e4, 101325, 5e6)] double p,
        [Values(280, 300)] double t)
    {
        var model = new OilPropertiesModel([Light, Heavy]);
        AssertMatchesState(model, pure ? Pure : Mix, p, t);
    }

    [Test]
    public void ModelWithoutOwnEvaluationUsesState([Values] bool pure) =>
        AssertMatchesState(new StateOnlyModel(), pure ? Pure : Mix, 5e6, 300);

    [Test]
    public void PureOilEvaluationAllocatesNothing()
    {
        var model = new OilPropertiesModel([Light, Heavy]);
        Evaluate(1);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = Evaluate(100);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(sum, Is.Positive);
        Assert.That(allocated, Is.Zero);

        double Evaluate(int count)
        {
            var total = 0.0;
            for (var i = 0; i < count; i++)
                total += model.EvaluateDensity(Pure, 1e6 + i, 300).Value +
                         model.EvaluateProperties(Pure, 1e6 + i, 300).KinematicViscosity;
            return total;
        }
    }

    [TestCase(0)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void EvaluationRejectsInvalidConditions(double value)
    {
        var model = new OilPropertiesModel([Light]);
        Assert.Throws<ArgumentException>(() => model.EvaluateDensity(Pure, value, 300));
        Assert.Throws<ArgumentException>(() => model.EvaluateDensity(Pure, 101325, value));
        Assert.Throws<ArgumentException>(() => model.EvaluateProperties(Pure, value, 300));
        Assert.Throws<ArgumentException>(() => model.EvaluateProperties(Pure, 101325, value));
    }

    [Test]
    public void EvaluationRejectsForeignPassport()
    {
        var model = new OilPropertiesModel([Light]);
        var unknown = new OilMixture([(Heavy, 1)]);
        var conflicting = new OilMixture([(Light with { Density = 810 }, 1)]);
        foreach (var mixture in new[] { unknown, conflicting })
        {
            Assert.Throws<ArgumentException>(() => model.EvaluateDensity(mixture, 101325, 300));
            Assert.Throws<ArgumentException>(() => model.EvaluateProperties(mixture, 101325, 300));
        }
    }

    [Test]
    public void DensityDoesNotEvaluateViscosity([Values] bool pure)
    {
        var model = new OilPropertiesModel([Light, Heavy], new LinearDensity(), new FailingViscosity(),
            new OilHeatCapacity());
        var mixture = pure ? Pure : Mix;

        Assert.That(model.EvaluateDensity(mixture, 1e6, 300).Value, Is.InRange(800, 900));
        Assert.Throws<NotSupportedException>(() => model.EvaluateProperties(mixture, 1e6, 300));
    }

    private static void AssertMatchesState(IFluidPropertiesModel model, OilMixture mixture, double p, double t)
    {
        var state = model.CreateState(mixture, p, t);
        var density = new FluidDensity(state.Density, state.DensityPressureDerivative);
        Assert.That(model.EvaluateDensity(mixture, p, t), Is.EqualTo(density));
        Assert.That(model.EvaluateProperties(mixture, p, t), Is.EqualTo(new FluidProperties(density,
            state.KinematicViscosity, state.KinematicViscosityPressureDerivative)));
    }

    private sealed class FailingViscosity : IOilViscosityModel
    {
        public (double Value, double Dp) Evaluate(OilPassport oil, double p, double t) =>
            throw new NotSupportedException();
    }

    // A third-party model written before the value methods existed.
    private sealed class StateOnlyModel : IFluidPropertiesModel
    {
        private readonly OilPropertiesModel _oils = new([Light, Heavy]);

        public void Validate(IFluidMixture mixture) => _oils.Validate(mixture);
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) => _oils.CreateMixture(fractions);
        public IFluidState CreateState(IFluidMixture mixture, double p, double t) => _oils.CreateState(mixture, p, t);
        public double Temperature(IFluidMixture mixture, double h) => _oils.Temperature(mixture, h);
    }
}
