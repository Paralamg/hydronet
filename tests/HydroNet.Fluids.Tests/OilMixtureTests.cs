using HydroNet.Fluids.Oil;
using NUnit.Framework;

namespace HydroNet.Fluids.Tests;

public class OilMixtureTests
{
    private static readonly OilPassport A = new(101, 100, 850, 101_325, null,
        new ViscosityData.Constant(1e-5), null, 260, 100);
    private static readonly OilPassport B = A with { Id = 102 };

    [Test]
    public void SplitBatch()
    {
        var equivalentA = A with { Viscosity = new ViscosityData.Constant(1e-5) };
        var mix = new OilMixture([(A, 0.25), (equivalentA, 0.50), (B, 0.25)]);

        Assert.That(mix.Fractions[A.Id], Is.EqualTo(0.75));
        Assert.That(mix.Fractions[B.Id], Is.EqualTo(0.25));
        Assert.That(mix.Fractions.Count, Is.EqualTo(2));
    }

    [Test]
    public void ConflictingPassports()
    {
        Assert.Throws<ArgumentException>(() => new OilMixture([(A, 0.5), (A with { Density = 999 }, 0.5)]));
        Assert.Throws<ArgumentException>(() => new OilMixture([(A, 1), (A with { Density = 999 }, 0)]));
    }

    [Test]
    public void EmptyMixture()
    {
        Assert.Throws<ArgumentException>(() => new OilMixture([]));
    }

    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(-0.25)]
    public void InvalidFraction(double weight)
    {
        Assert.Throws<ArgumentException>(() => new OilMixture([(A, weight), (B, 1 - weight)]));
    }

    [TestCase(1 - 2e-12)]
    [TestCase(1 + 2e-12)]
    public void RejectsTotalOutsideTolerance(double weight)
    {
        Assert.Throws<ArgumentException>(() => new OilMixture([(A, weight)]));
    }

    [TestCase(1 - 1e-12)]
    [TestCase(1 + 1e-12)]
    public void AcceptsTotalWithinTolerance(double weight)
    {
        Assert.DoesNotThrow(() => new OilMixture([(A, weight)]));
    }

    [Test]
    public void SumsManySmallFractionsOfTheSameBatch()
    {
        var mix = new OilMixture(Enumerable.Repeat((A, 1e-6), 1_000_000));

        Assert.That(mix.Fractions[A.Id], Is.EqualTo(1));
    }

    [Test]
    public void OmitsZerosAndCopiesInput()
    {
        var entries = new (OilPassport Passport, double Weight)[] { (A, 1), (B, 0) };
        var mix = new OilMixture(entries);
        entries[0] = (B, 1);

        Assert.That(mix.Fractions.Keys, Is.EqualTo(new[] { A.Id }));
        Assert.That(mix.Fractions[A.Id], Is.EqualTo(1));
        if (mix.Fractions is IDictionary<long, double> dictionary)
            Assert.Throws<NotSupportedException>(() => dictionary[A.Id] = 0);
    }
}
