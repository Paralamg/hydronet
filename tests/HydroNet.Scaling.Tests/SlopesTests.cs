using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Networks;
using HydroNet.Scaling.Report;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class SlopesTests
{
    private static readonly EnvironmentInfo Env = new("abc1234", "Test CPU", "Test OS", ".NET 10", 8);

    private string _directory = null!;

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory().FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, true);

    // A measured point of a network whose size grows with scale; step time and stages are per model second.
    private static PointOutcome Point(int scale, double step, double lu = 1, string series = "synthetic",
        double dx = 500, int threads = 1, double nsPerPoint = 20, string checksum = "ABC", bool stagesValid = true)
    {
        const double interval = 100;
        var spec = new RunSpec(series, "synthetic", scale, dx, false, threads, interval, 1);
        var stats = new NetworkStats(100 * scale, 1, 50 * scale, 1, 1, 1, 1, 1);
        var v = scale * interval;
        var stages = new StageTimes(v, v, v, v, v, v, v, v, lu * interval, v, v, v);
        return new PointOutcome(spec, new RunResult(spec, stats, 1000 * scale, 10 * scale, 9, 1, step, nsPerPoint,
            2, 3, 10, 11, 12, stages, stagesValid, 100, 0, checksum), null);
    }

    private string Report(params PointOutcome[] outcomes)
    {
        ReportWriter.Write(_directory, outcomes, Env);
        return File.ReadAllText(Path.Combine(_directory, "report.md"));
    }

    private static string Row(string report, string start) =>
        report.Split('\n').First(line => line.StartsWith(start, StringComparison.Ordinal));

    // Every measured and skipped point shows the commit it was measured at; a missing commit is shown as "?".
    [Test]
    public void TablesShowCommitOfEveryPoint()
    {
        var measured = Point(1, 1);
        measured = measured with { Median = measured.Median! with { Commit = "e896256" }, Commit = "e896256" };
        var unknown = Point(2, 2);
        var skipped = new PointOutcome(Point(4, 4).Spec, null, "timeout") { Commit = "1234567" };

        var report = Report(measured, unknown, skipped);

        Assert.Multiple(() =>
        {
            Assert.That(Row(report, "| synthetic | 1 |"), Does.EndWith("| e896256 |"));
            Assert.That(Row(report, "| synthetic | 2 |"), Does.EndWith("| ? |"));
            Assert.That(Row(report, "| synthetic | synthetic | 4 |"), Does.EndWith("| 1234567 |"));
            Assert.That(report, Does.Contain("Коммит отчёта: abc1234"));
        });
    }

    [Test]
    public void LinearDataGivesSlopeOne() =>
        Assert.That(Slopes.Fit([(1, 2), (2, 4), (4, 8)]), Is.EqualTo(1.0).Within(1e-12));

    [Test]
    public void QuadraticDataGivesSlopeTwo() =>
        Assert.That(Slopes.Fit([(1, 1), (2, 4), (4, 16)]), Is.EqualTo(2.0).Within(1e-12));

    [Test]
    public void TooFewPointsGiveNull()
    {
        var report = Report(Point(1, 1), Point(2, 2));

        Assert.Multiple(() =>
        {
            Assert.That(Slopes.Fit([(1, 2), (2, 4)]), Is.Null);
            Assert.That(report, Does.Contain("недостаточно точек"));
            Assert.That(report, Does.Not.Contain("NaN"));
        });
    }

    [Test]
    public void NonPositiveValuesGiveNull() =>
        Assert.That(Slopes.Fit([(1, 2), (2, 0), (4, 8)]), Is.Null);

    [Test]
    public void ReportFlagsSuperlinearStage()
    {
        var report = Report(Point(1, 1, lu: 1), Point(2, 2, lu: 4), Point(4, 4, lu: 16));

        Assert.Multiple(() =>
        {
            Assert.That(Row(report, "| Lu |"), Does.Contain("2,00").And.Contain("> 1,1").And.Contain("400,0 %"));
            Assert.That(Row(report, "| Prepare |"), Does.Contain("1,00").And.Contain("≤ 1,1"));
            Assert.That(Row(report, "| Итого на модельную секунду |"), Does.Contain("1,00").And.Contain("≤ 1,1"));
            Assert.That(Row(report, "| Стационар |"), Does.Contain("1,00").And.Contain("≤ 1,2"));
            Assert.That(report, Does.Contain("abc1234").And.Contain("Test CPU").And.Contain("TieredCompilation"));
        });
    }

    [Test]
    public void NetworksOfOneSeriesGetSeparateSlopes()
    {
        static PointOutcome Druzhba(PointOutcome o) => new(o.Spec with { Network = "druzhba" },
            o.Median! with { Spec = o.Spec with { Network = "druzhba" } }, null);
        // Druzhba is linear, synthetic is quadratic in the same sizes.
        var report = Report(
            Druzhba(Point(1, 1, series: "batches")), Druzhba(Point(2, 2, series: "batches")),
            Druzhba(Point(4, 4, series: "batches")),
            Point(1, 1, series: "batches"), Point(2, 4, series: "batches"), Point(4, 16, series: "batches"));

        var druzhba = Section(report, "## Ряд batches, сеть druzhba");
        var synthetic = Section(report, "## Ряд batches, сеть synthetic");

        Assert.Multiple(() =>
        {
            Assert.That(Row(druzhba, "| Итого на модельную секунду |"), Does.Contain("1,00").And.Contain("≤ 1,1"));
            Assert.That(Row(synthetic, "| Итого на модельную секунду |"), Does.Contain("2,00").And.Contain("> 1,1"));
            Assert.That(druzhba, Does.Not.Contain("| synthetic |"));
            Assert.That(Row(report, "- `batches`, сеть druzhba:"), Does.Contain("b = 1,00"));
            Assert.That(Row(report, "- `batches`, сеть synthetic:"), Does.Contain("b = 2,00"));
        });
    }

    [Test]
    public void SeriesOfOneNetworkKeepsItsPlainHeading()
    {
        var report = Report(Point(1, 1), Point(2, 2));

        Assert.That(report, Does.Contain("## Ряд synthetic\n").And.Contain("- `synthetic`: ")
            .And.Not.Contain(", сеть "));
    }

    // The text from a heading up to the next one.
    private static string Section(string report, string heading) =>
        report.Split("\n## ").Single(part => ("## " + part).StartsWith(heading + "\n", StringComparison.Ordinal));

    [Test]
    public void StagesOfInvalidPointsAreNotFitted()
    {
        var report = Report(Point(1, 1), Point(2, 2), Point(4, 4, stagesValid: false));

        Assert.That(Row(report, "| Lu |"), Does.Contain("недостаточно точек"));
    }

    [Test]
    public void ReportListsGridGrowthThreadsSpeedupAndSkips()
    {
        var report = Report(
            Point(4, 1, series: "grid", dx: 1000, nsPerPoint: 20),
            Point(4, 2, series: "grid", dx: 500, nsPerPoint: 30),
            Point(1, 8, series: "threads"),
            Point(1, 2, series: "threads", threads: 4),
            Point(1, 2, series: "threads", threads: 6, checksum: "XYZ"),
            new PointOutcome(new RunSpec("druzhba", "druzhba", 3, 500, false, 1, 120, 1), null, "timeout"));

        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain("50,0 %").And.Contain("> 20 %"));
            Assert.That(Row(report, "| 4 |"), Does.Contain("4,00").And.Contain("да"));
            Assert.That(Row(report, "| 6 |"), Does.Contain("нет"));
            Assert.That(report, Does.Contain("| druzhba | druzhba | 3 | 500 | 1 | timeout |"));
        });
    }
}
