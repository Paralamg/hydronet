using System.Globalization;
using System.Text.Json;
using HydroNet.Calibration.Archive;
using HydroNet.Projects.Description;
using NUnit.Framework;
using static HydroNet.Calibration.Tests.Archive.ArchiveSamples;

namespace HydroNet.Calibration.Tests.Archive;

public class ArchiveReportTests
{
    private static readonly DataPointDescription First =
        new(1, new DataPointLocation.AtNode(1), DataPointQuantity.GaugePressure, 15_000, false, "PT|1\nA");
    private static readonly StatusInterval Stuck = Interval(60, 120, DataStatus.Excluded, StatusReason.Stuck) with { Evidence = [2, 4] };

    private static readonly ArchiveCheckResult Result = new(From, To, 1234,
        [
            new PointCheckResult(First,
                [
                    Interval(0, 60, DataStatus.Good, StatusReason.None), Stuck with { To = From.AddMinutes(90) },
                    Interval(90, 180, DataStatus.Good, StatusReason.Override) with { Comment = "сверено с журналом" }
                ], [Stuck], [], new Dictionary<StatusReason, long> { [StatusReason.Spike] = 3 }, 0),
            new PointCheckResult(First with { Id = 2, Name = null }, [Interval(0, 180, DataStatus.Excluded, StatusReason.NoData)],
                [Interval(0, 180, DataStatus.Excluded, StatusReason.NoData)], [], new Dictionary<StatusReason, long>(), 0)
        ],
        new Dictionary<long, long> { [77] = 5 }, new Dictionary<string, long> { ["192"] = 1200, ["0"] = 29 }, ["похоже на МПа"]);

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public void MarkdownShowsSharesAndIntervals(string culture)
    {
        var text = WithCulture(culture, () => ArchiveReport.ToMarkdown(Result));
        Assert.That(text, Does.Contain("2026-08-01 00:00:00 – 2026-08-01 03:00:00 UTC"));
        Assert.That(text, Does.Contain(@"| 1 | PT\|1 A | 83.3 % | 0.0 % | 16.7 % | застывание |"));
        Assert.That(text, Does.Contain("| 2 |  | 0.0 % | 0.0 % | 100.0 % | нет данных |"));
        Assert.That(text, Does.Contain("2026-08-01 01:00:00 – 2026-08-01 01:30:00: исключён, застывание, сдвинулись точки 2, 4"));
        Assert.That(text, Does.Not.Contain("2026-08-01 00:00:00 – 2026-08-01 01:00:00"), "good intervals are not listed");
    }

    [Test]
    public void MarkdownShowsDecisionWithFinding() => Assert.That(ArchiveReport.ToMarkdown(Result), Does.Contain(
        "2026-08-01 01:30:00 – 2026-08-01 03:00:00: пригоден, решение инженера «сверено с журналом»; найдено: застывание"));

    [Test]
    public void MarkdownShowsCountsAndWarnings()
    {
        var text = ArchiveReport.ToMarkdown(Result);
        Assert.That(text, Does.Contain("похоже на МПа").And.Contain("| 192 | 1200 |").And.Contain("| 0 | 29 |"));
        Assert.That(text, Does.Contain("| 1 | скачок | 3 |"));
        Assert.That(text, Does.Contain("не обезличен"));
    }

    [Test]
    public void MarkdownLimitsLongLists()
    {
        var many = Enumerable.Range(0, 60).Select(i => Interval(3 * i, 3 * i + 1, DataStatus.Excluded, StatusReason.Gap)).ToArray();
        var text = ArchiveReport.ToMarkdown(Result with { Points = [Result.Points[0] with { Intervals = many, Findings = many }] });
        Assert.That(text.Split('\n').Count(line => line.Contains("пропуск,") || line.EndsWith("пропуск")), Is.EqualTo(50));
        Assert.That(text, Does.Contain("ещё 10").And.Contain("archive-report.json"));
    }

    [Test]
    public void SharesSumToHundred()
    {
        var thirds = Result with
        {
            Points = [Result.Points[0] with { Intervals = [Interval(0, 60, DataStatus.Good, StatusReason.None),
                Interval(60, 120, DataStatus.Doubtful, StatusReason.Stuck), Interval(120, 180, DataStatus.Excluded, StatusReason.Gap)] }]
        };
        Assert.That(ArchiveReport.ToMarkdown(thirds), Does.Contain("| 33.4 % | 33.3 % | 33.3 % |"));
    }

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public void JsonKeepsEverything(string culture)
    {
        var root = JsonDocument.Parse(WithCulture(culture, () => ArchiveReport.ToJson(Result))).RootElement;
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("from").GetString(), Is.EqualTo("2026-08-01T00:00:00Z"));
        var point = root.GetProperty("points")[0];
        Assert.That(point.GetProperty("id").GetInt64(), Is.EqualTo(1));
        Assert.That(point.GetProperty("intervals").GetArrayLength(), Is.EqualTo(3));
        var stuck = point.GetProperty("findings")[0];
        Assert.That((stuck.GetProperty("status").GetString(), stuck.GetProperty("reason").GetString()), Is.EqualTo(("excluded", "stuck")));
        Assert.That(stuck.GetProperty("evidence").EnumerateArray().Select(id => id.GetInt64()), Is.EqualTo(new[] { 2, 4 }));
        Assert.That(point.GetProperty("bad_samples")[0].GetProperty("count").GetInt64(), Is.EqualTo(3));
        Assert.That(point.TryGetProperty("windows", out _), Is.False);
        Assert.That(root.GetProperty("unknown_data_points")[0].GetProperty("id").GetInt64(), Is.EqualTo(77));
        Assert.That(root.GetProperty("quality_codes").GetArrayLength(), Is.EqualTo(2));
        Assert.That(root.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
    }

    [Test]
    public void SummaryCountsPoints() => Assert.That(ArchiveReport.Summary(Result),
        Does.Contain("измерения: 1234").And.Contain("точки данных: 2").And.Contain("без данных: 1"));

    private static StatusInterval Interval(double from, double to, DataStatus status, StatusReason reason) =>
        new(From.AddMinutes(from), From.AddMinutes(to), status, reason, []);

    private static string WithCulture(string culture, Func<string> action)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
