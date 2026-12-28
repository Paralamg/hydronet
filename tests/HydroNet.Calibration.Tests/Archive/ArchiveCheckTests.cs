using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HydroNet.Calibration.Archive;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects;
using HydroNet.Projects.Validation;
using NUnit.Framework;
using static HydroNet.Calibration.Tests.Archive.ArchiveSamples;

namespace HydroNet.Calibration.Tests.Archive;

public class ArchiveCheckTests
{
    [Test]
    public async Task HealthyArchiveIsGood()
    {
        var result = await Run(Drift());
        Assert.That((result.From, result.To, result.SampleCount), Is.EqualTo((From, To, 541L)));
        Assert.That(result.Warnings, Is.Empty);
        foreach (var point in result.Points)
            Assert.That(Timeline(point), Is.EqualTo(new[] { (0.0, 180.0, DataStatus.Good, StatusReason.None) }));
    }

    [Test]
    public async Task StuckSensorIsExcludedWithEvidence()
    {
        var point = Point(await Run(StuckSecond()), 2);
        Assert.That(Timeline(point), Is.EqualTo(new[]
        {
            (0.0, 30.0, DataStatus.Good, StatusReason.None), (30.0, 150.0, DataStatus.Excluded, StatusReason.Stuck),
            (150.0, 180.0, DataStatus.Good, StatusReason.None)
        }));
        Assert.That(point.Intervals[1].Evidence, Is.EqualTo(new[] { 1, 3 }));
    }

    [Test]
    public async Task WorstStatusWinsAndIntervalsCoverPeriod()
    {
        // Stuck from 30 to 150, uncertain quality from 100 to 170.
        var codes = new QualityCodes(new HashSet<string>(), new HashSet<string> { "64" }, new HashSet<string>());
        var result = await Run(StuckSecond().Select(sample =>
                sample.DataPoint == 2 && sample.Time.Minute() is >= 100 and < 170 ? sample with { Quality = "64" } : sample),
            ArchiveSettings.Default with { Quality = codes });
        var point = Point(result, 2);
        Assert.That(Timeline(point), Is.EqualTo(new[]
        {
            (0.0, 30.0, DataStatus.Good, StatusReason.None), (30.0, 150.0, DataStatus.Excluded, StatusReason.Stuck),
            (150.0, 170.0, DataStatus.Doubtful, StatusReason.UncertainQuality), (170.0, 180.0, DataStatus.Good, StatusReason.None)
        }));
        Assert.That(point.Findings.Select(item => item.Reason), Is.EquivalentTo(new[] { StatusReason.Stuck, StatusReason.UncertainQuality }));
    }

    [Test]
    public async Task OverrideWinsAndKeepsFinding()
    {
        var decision = new StatusOverride(2, From.AddMinutes(60), To.AddDays(1), DataStatus.Good, "сверено с журналом");
        var point = Point(await Run(StuckSecond(), ArchiveSettings.Default with { Overrides = [decision] }), 2);
        Assert.That(Timeline(point), Is.EqualTo(new[]
        {
            (0.0, 30.0, DataStatus.Good, StatusReason.None), (30.0, 60.0, DataStatus.Excluded, StatusReason.Stuck),
            (60.0, 180.0, DataStatus.Good, StatusReason.Override)
        }));
        Assert.That(point.Intervals[2].Comment, Is.EqualTo("сверено с журналом"));
        Assert.That(point.Findings.Single().To.Minute(), Is.EqualTo(150));
    }

    [Test]
    public void RejectsWrongOverrides()
    {
        var decision = new StatusOverride(77, From, To, DataStatus.Good);
        Assert.That(Assert.ThrowsAsync<ProjectException>(() => Run(Drift(), ArchiveSettings.Default with { Overrides = [decision] }))!.Message,
            Does.Contain("77"));
        decision = decision with { DataPoint = 2 };
        Assert.ThrowsAsync<ProjectException>(() => Run(Drift(), ArchiveSettings.Default with { Overrides = [decision, decision] }));
    }

    [Test]
    public async Task ReportsUnknownDataPoints()
    {
        var extra = Enumerable.Range(0, 5).Select(i => new Sample(To, 70 + i % 2, 1, null));
        var result = await Run(Drift().Concat(extra), to: To.AddMinutes(1));
        Assert.That(result.UnknownDataPoints, Is.EquivalentTo(new Dictionary<long, long> { [70] = 3, [71] = 2 }));
        Assert.That(result.Warnings, Has.Count.EqualTo(2).And.Some.Contains("70").And.Some.Contains("71"));
    }

    [Test]
    public async Task PointWithoutSamplesHasNoData() =>
        Assert.That(Timeline(Point(await Run(Drift().Where(sample => sample.DataPoint != 3)), 3)),
            Is.EqualTo(new[] { (0.0, 180.0, DataStatus.Excluded, StatusReason.NoData) }));

    [Test]
    public async Task WarnsAboutUndescribedQuality()
    {
        var result = await Run(Drift().Select(sample => sample with { Quality = "0" }));
        Assert.That(result.QualityCodes, Is.EquivalentTo(new Dictionary<string, long> { ["0"] = 541 }));
        Assert.That(result.Warnings.Single(), Does.Contain("archive.json"));
        Assert.That(result.Points.SelectMany(point => point.Findings), Is.Empty);
    }

    [Test]
    public async Task WarnsAboutUnit()
    {
        var result = await Run(Drift().Select(sample => sample.DataPoint == 2 ? sample with { Value = sample.Value / 1e6 } : sample));
        Assert.That(result.Warnings.Single(), Does.Contain("PT-2").And.Contain("МПа"));
    }

    [Test]
    public async Task CommonSilenceIsNotStuck()
    {
        var result = await Run(Drift().Where(sample => sample.Time.Minute() is < 60 or >= 100));
        foreach (var point in result.Points.Where(point => point.Point.Id != 4))
            Assert.That(point.Findings.Select(item => (item.From.Minute(), item.To.Minute(), item.Reason)),
                Is.EqualTo(new[] { (69.0, 100.0, StatusReason.Gap) }));
    }

    [Test]
    public async Task CustomSourceMatchesCsv()
    {
        var samples = StuckSecond().ToArray();
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(path, samples.Select(sample => string.Create(CultureInfo.InvariantCulture,
                $"{sample.Time:yyyy-MM-ddTHH:mm:ss}Z;{sample.DataPoint};{sample.Value:R}")).Prepend("time;data_point;value"));
            var file = await ArchiveCheck.RunAsync(Project(), new CsvMeasurementSource(path), From, To);
            Assert.That(ToJson(file), Is.EqualTo(ToJson(await Run(samples))));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void RejectsBrokenSource()
    {
        Assert.ThrowsAsync<MeasurementException>(() => Run(Drift().Reverse()));
        Assert.ThrowsAsync<MeasurementException>(() => Run([new Sample(DateTime.SpecifyKind(From, DateTimeKind.Unspecified), 1, 1, null)]));
    }

    [Test]
    public void RejectsEmptyPeriod()
    {
        Assert.ThrowsAsync<ArgumentException>(() => Run(Drift(), from: To, to: From));
        Assert.ThrowsAsync<ArgumentException>(() => Run(Drift(), from: DateTime.SpecifyKind(From, DateTimeKind.Local), to: To));
        Assert.ThrowsAsync<MeasurementException>(() => Run(Drift(), from: To.AddDays(1), to: To.AddDays(2)));
        Assert.ThrowsAsync<MeasurementException>(() => ArchiveCheck.RunAsync(Project(), new ListSource([new Sample(From, 1, 5e6, null)])));
    }

    [Test]
    public void RejectsWindowThatDoesNotDivideDay() => Assert.ThrowsAsync<ArgumentException>(() =>
        Run(Drift(), ArchiveSettings.Default with { Thresholds = new CheckThresholds { Window = TimeSpan.FromMinutes(7) } }));

    [Test]
    public async Task PeriodDefaultsToData()
    {
        var result = await ArchiveCheck.RunAsync(Project(), new ListSource(Drift()));
        Assert.That((result.From, result.To), Is.EqualTo((From, From.AddMinutes(179))));
        Assert.That(result.Points, Is.All.Matches<PointCheckResult>(point => point.Findings.Count == 0));
    }

    [Test]
    public async Task ReportsProgressAndCancels()
    {
        var reports = new List<ArchiveProgress>();
        await ArchiveCheck.RunAsync(Project(), new ListSource(Enumerable.Range(0, 2_100_000).Select(i =>
            new Sample(From.AddMilliseconds(i), 1, 5e6, null))), progress: new Listener(reports.Add));
        Assert.That(reports.Select(report => report.SampleCount), Is.EqualTo(new[] { 1_000_000, 2_000_000 }));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.That(async () => await ArchiveCheck.RunAsync(Project(), new ListSource(Drift()), token: cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    [TestCase(1, 0, 600)]
    [TestCase(5, 0, 600)]
    [TestCase(10, 0, 600)]
    [TestCase(30, 0, 7200)]
    [TestCase(0, 6, 86400)]
    public async Task LateAnswerToNewRegimeIsNotStuck(int period, int delay, double maxGap)
    {
        // Ten steady hours, then a new regime at minute 601. Point 2 is polled more rarely than its neighbours or is
        // recorded on change (period 0) and answers a few minutes later.
        var project = Project();
        project = new PipelineProject(project.Description with
        {
            DataPoints = [.. project.Description.DataPoints.Select(point => point.Id == 2 ? point with { MaxGap = maxGap } : point)]
        }, project.Regimes);
        var samples = Enumerable.Range(0, 720).SelectMany(minute => new long[] { 1, 2, 3 }
            .Where(point => point != 2 || (period > 0 ? minute % period == 0 : minute == 0 || minute == 601 + delay))
            .Select(point => new Sample(From.AddMinutes(minute), point, (minute >= 601 ? 5e6 : 4e6) + (point == 2 ? 0 : minute % 7), null)));
        var result = await ArchiveCheck.RunAsync(project, new ListSource(samples), From, From.AddMinutes(720));
        Assert.That(Point(result, 2).Findings, Is.Empty);
    }

    [Test]
    public void RejectsImplausiblyLongPeriod()
    {
        var wrong = new Sample(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1, 5e6, null);
        var error = Assert.ThrowsAsync<MeasurementException>(() => ArchiveCheck.RunAsync(Project(), new ListSource(Drift().Prepend(wrong))))!;
        Assert.That(error.Message, Does.Contain("1970-01-01").And.Contain("2026-08-01"));
        Assert.ThrowsAsync<ArgumentException>(() => Run(Drift(), from: wrong.Time));
        Assert.ThrowsAsync<MeasurementException>(() =>
            ArchiveCheck.RunAsync(Project(), new ListSource([wrong]), to: To));
    }

    [Test]
    public async Task WarnsAboutUnfinishedLastLine()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string text = "time;data_point;value\n2026-08-01T00:00:00Z;1;5000000\n2026-08-01T00:01:00Z;1;5000000";
            await File.WriteAllTextAsync(path, text);
            var result = await ArchiveCheck.RunAsync(Project(), new CsvMeasurementSource(path));
            Assert.That(result.Warnings.Single(), Does.Contain("обрезан").And.Contain(":3"));
            await File.WriteAllTextAsync(path, text + "\n");
            Assert.That((await ArchiveCheck.RunAsync(Project(), new CsvMeasurementSource(path))).Warnings, Is.Empty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IEnumerable<Sample> StuckSecond() => Drift().Select(sample =>
        sample.DataPoint == 2 && sample.Time.Minute() is >= 30 and < 150 ? sample with { Value = 4.06e6 } : sample);

    private static Task<ArchiveCheckResult> Run(IEnumerable<Sample> samples, ArchiveSettings? settings = null, DateTime? from = null,
        DateTime? to = null) => ArchiveCheck.RunAsync(Project(), new ListSource(samples), from ?? From, to ?? To, settings);

    private static PointCheckResult Point(ArchiveCheckResult result, long id) => result.Points.Single(point => point.Point.Id == id);

    private static IEnumerable<(double, double, DataStatus, StatusReason)> Timeline(PointCheckResult point) =>
        point.Intervals.Select(item => (item.From.Minute(), item.To.Minute(), item.Status, item.Reason));

    private static string ToJson(ArchiveCheckResult result) => JsonSerializer.Serialize(result,
        new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals });

    private sealed class Listener(Action<ArchiveProgress> report) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => report(value);
    }
}
