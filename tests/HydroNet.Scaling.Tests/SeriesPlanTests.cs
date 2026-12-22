using HydroNet.Scaling.Measure;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class SeriesPlanTests
{
    private static PointOutcome Skipped(string series) =>
        new(new RunSpec(series, "synthetic", 1, 500, false, 1, 120, 1), null, "timeout");

    [Test]
    public void CountFailureSkipsOnlyThatPoint()
    {
        var (specs, failed) = SeriesPlan.Create("druzhba", 1000, [],
            spec => spec.Size == 2 ? throw new InvalidOperationException("no convergence\ndetails") : 10);

        Assert.Multiple(() =>
        {
            Assert.That(specs.Select(s => s.Size), Is.EqualTo(new[] { 1, 3, 4 }));
            Assert.That(failed.Select(o => (o.Spec.Size, o.SkipReason)),
                Is.EqualTo(new[] { (2, (string?)"error: no convergence") }));
        });
    }

    [TestCase("synthetic")]
    [TestCase("batches")]
    [TestCase("threads")]
    public void UnitCountFailureSkipsSyntheticSeries(string series)
    {
        var (specs, failed) = SeriesPlan.Create(series, null, [],
            _ => throw new InvalidOperationException("singular"));

        Assert.Multiple(() =>
        {
            Assert.That(specs, Is.Empty);
            Assert.That(failed.Select(o => (o.Spec.Series, o.SkipReason)),
                Is.EqualTo(new[] { (series, (string?)"error: singular") }));
        });
    }

    [Test]
    public void ThreadsAreSkippedWhenNoSyntheticPointWasMeasured()
    {
        var (specs, failed) = SeriesPlan.Create("threads", null, [Skipped("synthetic")],
            _ => throw new AssertionException("must not count"));

        Assert.Multiple(() =>
        {
            Assert.That(specs, Is.Empty);
            Assert.That(failed.Select(o => o.Spec.Threads), Is.EqualTo(new[] { 1, 4, 6 }));
            Assert.That(failed.Select(o => o.SkipReason), Is.All.EqualTo("no synthetic point measured"));
        });
    }
}
