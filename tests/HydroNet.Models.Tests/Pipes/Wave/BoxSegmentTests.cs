using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Laws;
using HydroNet.Models.Pipes.Wave;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes.Wave;

public class BoxSegmentTests
{
    private static readonly OilPassport Oil = new(1, 1, 850, 1e6, 1.5e9,
        new ViscosityData.Constant(1e-5), 2000, 260, 100);
    private static readonly OilPropertiesModel Properties = new([Oil]);
    private static readonly FluidProperties Fluid = Properties.EvaluateProperties(new OilMixture([(Oil, 1)]), 3e6, 293.15);

    private const double Diameter = 0.5, WaveSpeed = 1100;
    private static readonly double Area = Math.PI * Diameter * Diameter / 4;

    private static BoxSegment Segment(double length, double heightDifference = 0) =>
        new(length, Area, WaveSpeed, Fluid, Diameter, 1e-4, heightDifference, 1);

    private static double Apply(BoxRow row, double p1, double m1, double p2, double m2) =>
        row.InletPressure * p1 + row.InletFlow * m1 + row.OutletPressure * p2 + row.OutletFlow * m2 - row.Rhs;

    [TestCase(300.0, 0.0)]
    [TestCase(300.0, 12.0)]
    [TestCase(-150.0, -5.0)]
    public void SteadyLayerSatisfiesBothRows(double flow, double heightDifference)
    {
        const double length = 300, p1 = 3e6;
        var law = MassFlowLaws.Pipe(0, flow, Fluid, Diameter, length, 1e-4, heightDifference, 1);
        var p2 = p1 + law.Factor;
        var segment = Segment(length, heightDifference);

        var (continuity, momentum) = segment.Equations(0.5, p1, flow, p2, flow);

        Assert.Multiple(() =>
        {
            Assert.That(Apply(continuity, p1, flow, p2, flow), Is.EqualTo(0).Within(1e-9 * Math.Abs(continuity.Rhs)));
            Assert.That(Apply(momentum, p1, flow, p2, flow), Is.EqualTo(0).Within(1e-9 * Math.Abs(momentum.Rhs)));
        });
    }

    [Test]
    public void ContinuityConservesMass()
    {
        const double length = 300, dt = 0.5;
        var segment = Segment(length);
        var (p1, m1, p2, m2) = (3.0e6, 320.0, 2.99e6, 280.0);
        var (continuity, _) = segment.Equations(dt, p1, m1, p2, m2);

        // Any new layer that satisfies the continuity row: pick new flows and solve for the new mean pressure.
        var (m1New, m2New) = (330.0, 260.0);
        var p2New = 2.995e6;
        var p1New = (continuity.Rhs - continuity.InletFlow * m1New - continuity.OutletFlow * m2New -
                     continuity.OutletPressure * p2New) / continuity.InletPressure;

        var storedChange = Area * length * ((p1New + p2New) - (p1 + p2)) / (2 * WaveSpeed * WaveSpeed);
        var inflow = dt * (0.5 * (m1New - m2New) + 0.5 * (m1 - m2));
        Assert.That(storedChange, Is.EqualTo(inflow).Within(1e-12 * Math.Abs(inflow)));
    }

    [Test]
    public void VeryShortSegmentStaysFinite()
    {
        var segment = Segment(1);
        var (continuity, momentum) = segment.Equations(500.0 / WaveSpeed, 3e6, 300, 2.9999e6, 300);
        double[] coefficients =
        [
            continuity.InletPressure, continuity.InletFlow, continuity.OutletPressure, continuity.OutletFlow,
            continuity.Rhs, momentum.InletPressure, momentum.InletFlow, momentum.OutletPressure, momentum.OutletFlow,
            momentum.Rhs
        ];
        Assert.That(coefficients, Has.All.Matches<double>(double.IsFinite));

        // With both end pressures given, the two rows determine both end flows.
        var determinant = continuity.InletFlow * momentum.OutletFlow - continuity.OutletFlow * momentum.InletFlow;
        Assert.That(Math.Abs(determinant), Is.GreaterThan(1e-6));
    }
}
