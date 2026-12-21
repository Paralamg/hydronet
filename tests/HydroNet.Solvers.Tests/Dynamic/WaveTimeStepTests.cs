using HydroNet.Solvers.Dynamic;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Dynamic;

public class WaveTimeStepTests
{
    [TestCase(1150, 1000, 2)]
    [TestCase(1100, 125, 9)]
    [TestCase(900, 1000, 1)]
    [TestCase(1100, 550, 2)]
    public void ChoosesSmallestDivisionThatKeepsCellsWithinLimit(double waveSpeed, double maxSegment, int divisions)
    {
        var (k, step) = WaveTimeStep.Choose(waveSpeed, maxSegment);
        Assert.Multiple(() =>
        {
            Assert.That(k, Is.EqualTo(divisions));
            Assert.That(step, Is.EqualTo(1.0 / divisions));
        });
    }

    [Test]
    public void RoundingOfAnExactRatioDoesNotAddADivision() =>
        Assert.That(WaveTimeStep.Choose(1100, 1100.0 / 3).Divisions, Is.EqualTo(3));

    [TestCase(0, 100)]
    [TestCase(-1, 100)]
    [TestCase(1000, 0)]
    [TestCase(double.NaN, 100)]
    [TestCase(1000, double.PositiveInfinity)]
    public void RejectsInvalidArguments(double waveSpeed, double maxSegment) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveTimeStep.Choose(waveSpeed, maxSegment));

    [Test]
    public void RejectsDivisionsBeyondIntegerRange() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveTimeStep.Choose(1e12, 1e-3));
}
