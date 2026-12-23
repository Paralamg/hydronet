using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Laws;
using HydroNet.Models.Pipes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Laws;

public class MassFlowLawsTests
{
    // При 1 МПа объёмы партий равны, ρ = 850 кг/м³, ν = 33,75 мм²/с.
    private static readonly OilPassport Light = new(1, 1, 800, 1e6, 1e9,
        new ViscosityData.Constant(1e-5), 2000, 260, 100);
    private static readonly OilPassport Heavy = new(2, 1, 900, 1e6, 2e9,
        new ViscosityData.Constant(8e-5), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Light, Heavy]);
    private static readonly OilMixture Mix = new([(Light, 8d / 17), (Heavy, 9d / 17)]);

    [TestCase("Pipe", 0.0)]
    [TestCase("Pipe", 1e-3)]
    [TestCase("Pipe", -1e-3)]
    [TestCase("Pipe", 2.25)]
    [TestCase("Pipe", -2.25)]
    [TestCase("Pipe", 6.75)]
    [TestCase("Pipe", -6.75)]
    [TestCase("Pipe", 22.5)]
    [TestCase("Pipe", -22.5)]
    [TestCase("Valve", 0.0)]
    [TestCase("Valve", 1e-3)]
    [TestCase("Valve", -1e-3)]
    [TestCase("Valve", 22.5)]
    [TestCase("Valve", -22.5)]
    [TestCase("Pump", 0.0)]
    [TestCase("Pump", 1e-3)]
    [TestCase("Pump", -1e-3)]
    [TestCase("Pump", 22.5)]
    [TestCase("Pump", -22.5)]
    public void MassTangents(string law, double g)
    {
        const double pin = 1.2e6, pout = 0.8e6;
        ArcParameters Evaluate(double p1, double p2, double mass)
        {
            var oil = Properties.EvaluateProperties(Mix, (p1 + p2) / 2, 293.15);
            return law switch
            {
                "Pipe" => MassFlowLaws.Pipe(p1 - p2, mass, oil, 0.1, 20_000, 0.0001, 12, 1.15),
                "Valve" => MassFlowLaws.Valve(p1 - p2, mass, oil.Density, 0.1, 100),
                "Pump" => MassFlowLaws.Pump(p1 - p2, mass, oil.Density, 0.8, [120, -0.5, -0.003]),
                _ => throw new ArgumentOutOfRangeException(nameof(law))
            };
        }

        var actual = Evaluate(pin, pout, g);
        var dG = Difference(x => Evaluate(pin, pout, x).Factor, g);
        var dPin = Difference(x => Evaluate(x, pout, g).Factor, pin);
        var dPout = Difference(x => Evaluate(pin, x, g).Factor, pout);
        TestContext.WriteLine($"Ошибки G, p₁, p₂: {actual.FlowRateDerivative - dG:E4}, " +
                              $"{actual.InletPressureDerivative - dPin:E4}, {actual.OutletPressureDerivative - dPout:E4}");
        Assert.That(actual.FlowRateDerivative, Is.EqualTo(dG).Within(Scale(dG)));
        Assert.That(actual.InletPressureDerivative, Is.EqualTo(dPin).Within(Scale(dPin)));
        Assert.That(actual.OutletPressureDerivative, Is.EqualTo(dPout).Within(Scale(dPout)));
    }

    [Test]
    public void LaminarFrictionDependsOnViscosityAndNotOnDensityAtFixedMassFlow()
    {
        var oil = Properties.EvaluateProperties(Mix, 1e6, 293.15);
        var pipe = MassFlowLaws.Pipe(0, 2.25, oil, 0.1, 20_000, 0.0001, 0, 1.15);
        // Закон Пуазёйля при заданном G. Разные модули упругости дают ν′/ν = 2,5·10⁻¹⁰ Па⁻¹.
        var slope = -128 * 33.75e-6 * 20_000 * 1.15 / (Math.PI * Math.Pow(0.1, 4));
        var correction = slope * 2.25 * 2.5e-10 / 2;
        Assert.That(pipe.Factor, Is.EqualTo(slope * 2.25).Within(1e-8));
        Assert.That(pipe.FlowRateDerivative, Is.EqualTo(slope).Within(1e-8));
        Assert.That(pipe.InletPressureDerivative, Is.EqualTo(1 + correction).Within(1e-13));
        Assert.That(pipe.OutletPressureDerivative, Is.EqualTo(-1 + correction).Within(1e-13));
    }

    // Re ≈ 440·|G| here, so Re = 1 lies between 0.002 and 0.003 kg/s.
    [TestCase(0.0)]
    [TestCase(1e-4)]
    [TestCase(-1e-4)]
    [TestCase(2e-3)]
    [TestCase(2.25)]
    public void PipeIsPoiseuilleDownToZeroFlow(double g)
    {
        var oil = Properties.EvaluateProperties(Mix, 1e6, 293.15);
        var pipe = MassFlowLaws.Pipe(0, g, oil, 0.1, 20_000, 0.0001, 0, 1.15);
        var slope = -128 * 33.75e-6 * 20_000 * 1.15 / (Math.PI * Math.Pow(0.1, 4));
        Assert.That(pipe.Factor, Is.EqualTo(slope * g).Within(1e-8));
        Assert.That(pipe.FlowRateDerivative, Is.EqualTo(slope).Within(1e-8));
    }

    [Test]
    public void PressureChangesUseWorkingFlowAndScaledPumpHead()
    {
        var oil = Properties.EvaluateProperties(Mix, 1e6, 293.15);
        var mass = 850 * Math.PI * 0.1 * 0.1 / 4 * 2; // u = 2 м/с
        var valve = MassFlowLaws.Valve(1000, -mass, oil.Density, 0.1, 3);
        var pump = MassFlowLaws.Pump(1000, 6.8, oil.Density, 0.8, [120, -0.5]); // Q/s = 36 м³/ч
        Assert.That(valve.Factor, Is.EqualTo(6100).Within(SmoothedLaws.Smoothing + 1e-9));
        Assert.That(pump.Factor, Is.EqualTo(1000 + 850 * 9.81 * 0.64 * 102).Within(1e-9));
    }

    [Test]
    public void ValveLawIsOddMonotoneAndWithinSmoothingPressure()
    {
        var k = SmoothedLaws.ValveCoefficient(3, 0.1, 850);
        var previous = 0.0;
        for (var power = -36; power <= 16; power++)
        {
            var g = Math.Pow(10, power / 4.0);
            var loss = ValveLoss(g);
            Assert.That(ValveLoss(-g), Is.EqualTo(-loss));
            Assert.That(loss, Is.GreaterThan(previous));
            Assert.That(loss - k * g * g,
                Is.InRange(-1e-12 * k * g * g, SmoothedLaws.Smoothing + 1e-12 * k * g * g), $"G = {g}");
            previous = loss;
        }

        static double ValveLoss(double g) => -MassFlowLaws.Valve(0, g, ReferenceOil.Density, 0.1, 3).Factor;
    }

    [Test]
    public void ValveSlopeAtZeroFlowIsFinite()
    {
        var k = SmoothedLaws.ValveCoefficient(3, 0.1, 850);
        var valve = MassFlowLaws.Valve(0, 0, ReferenceOil.Density, 0.1, 3);
        Assert.That(valve.Factor, Is.Zero);
        Assert.That(valve.FlowRateDerivative, Is.EqualTo(-Math.Sqrt(2 * k * SmoothedLaws.Smoothing)).Within(1e-12));
    }

    private static FluidProperties ReferenceOil => Properties.EvaluateProperties(Mix, 1e6, 293.15);

    // Re ≈ 440·|G| here: zero, below the cut-off |Re| = 1, laminar, Dunlop transition and Isaev turbulence, both ways.
    [TestCase(0.0)]
    [TestCase(1e-4)]
    [TestCase(2.25)]
    [TestCase(-2.25)]
    [TestCase(4.6)]
    [TestCase(6.75)]
    [TestCase(-6.75)]
    [TestCase(22.5)]
    [TestCase(-22.5)]
    [TestCase(450.0)]
    public void FrozenFrictionEqualsPipeLawBitwise(double g)
    {
        var oil = Properties.EvaluateProperties(Mix, 1e6, 293.15);
        var friction = new FrozenPipeFriction(oil, 0.1, 250, 0.0001, 12, 1.15);
        var (residual, slope) = friction.At(g);
        var law = MassFlowLaws.Pipe(0, g, oil, 0.1, 250, 0.0001, 12, 1.15);
        Assert.That(BitConverter.DoubleToInt64Bits(residual), Is.EqualTo(BitConverter.DoubleToInt64Bits(law.Factor)));
        Assert.That(BitConverter.DoubleToInt64Bits(slope),
            Is.EqualTo(BitConverter.DoubleToInt64Bits(law.FlowRateDerivative)));
    }

    [TestCase(0.5)]
    [TestCase(1.0)]
    [TestCase(1500.0)]
    [TestCase(2000.0)]
    [TestCase(2000.5)]
    [TestCase(3999.9)]
    [TestCase(4000.0)]
    [TestCase(1e5)]
    [TestCase(1e8)]
    public void PreparedResistanceEqualsDirectBitwise(double reynolds)
    {
        foreach (var relative in new[] { 0.0, 1e-5, 2e-3 })
        {
            var prepared = PipeHydraulicResistance.Prepare(relative);
            var (value, derivative) = PipeHydraulicResistance.Evaluate(reynolds, prepared);
            var (expected, expectedDerivative) = PipeHydraulicResistance.Evaluate(reynolds, relative);
            Assert.That(BitConverter.DoubleToInt64Bits(value), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)));
            Assert.That(BitConverter.DoubleToInt64Bits(derivative),
                Is.EqualTo(BitConverter.DoubleToInt64Bits(expectedDerivative)));
        }
    }

    private static double Scale(double x) => 1e-5 * Math.Max(1, Math.Abs(x));

    private static double Difference(Func<double, double> f, double x)
    {
        var h = Scale(x);
        return (f(x + h) - f(x - h)) / (2 * h);
    }
}
