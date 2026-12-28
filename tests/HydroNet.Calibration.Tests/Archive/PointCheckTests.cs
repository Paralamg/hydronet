using HydroNet.Calibration.Archive;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects.Description;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Calibration.Tests.Archive;

public class PointCheckTests
{
    private const double Usual = 5e6;

    private static readonly DateTime From = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), To = From.AddHours(2);
    private static readonly DataPointDescription Pressure =
        new(1, new DataPointLocation.AtNode(Middle), DataPointQuantity.GaugePressure, 15_000, false);
    private static readonly DataPointDescription Frequency =
        new(2, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false);
    private static readonly DataPointDescription VolumeFlow =
        new(3, new DataPointLocation.OnArc(FirstPipe), DataPointQuantity.WorkingVolumeFlowRate, 0.005, true);
    private static readonly QualityCodes Codes =
        new(new HashSet<string> { "192" }, new HashSet<string> { "64" }, new HashSet<string> { "0" });

    [Test]
    public void SteadySeriesIsGood()
    {
        var check = Run(Pressure, Minutes(0, 120));
        Assert.That(check.Findings, Is.Empty);
        Assert.That(check.Windows, Has.Count.EqualTo(24));
        Assert.That(check.Windows, Is.All.Matches<WindowSummary>(window => window is { Count: 5, BadCount: 0 }));
        Assert.That(check.Windows[3].Start, Is.EqualTo(From.AddMinutes(15)));
    }

    [Test]
    public void GapStartsAfterAllowedSilence()
    {
        var series = Minutes(0, 31).Concat(Minutes(70, 120)).ToArray();
        AssertFindings(Run(Pressure, series), (40, 70, DataStatus.Excluded, StatusReason.Gap));
        AssertFindings(Run(Pressure with { MaxGap = 86400 }, series));
        Assert.That(Run(Pressure, series).Windows[10], Is.EqualTo(new WindowSummary(From.AddMinutes(50), double.NaN, double.NaN, double.NaN, 0, 0)));
    }

    [Test]
    public void GapAtPeriodEdges() => AssertFindings(Run(Pressure, Minutes(20, 91)),
        (0, 20, DataStatus.Excluded, StatusReason.Gap), (100, 120, DataStatus.Excluded, StatusReason.Gap));

    [Test]
    public void ShortSilenceAtStartIsAllowed() => AssertFindings(Run(Pressure, Minutes(9, 120)));

    [Test]
    public void LongMaxGapDoesNotHideUnknownStart()
    {
        AssertFindings(Run(Pressure with { MaxGap = 86400 }, Minutes(50, 120)), (0, 50, DataStatus.Excluded, StatusReason.Gap));
        AssertFindings(Run(Pressure with { MaxGap = 86400 }, Minutes(9, 120)));
    }

    [Test]
    public void PointWithoutSamplesHasNoData()
    {
        AssertFindings(Run(Pressure, []), (0, 120, DataStatus.Excluded, StatusReason.NoData));
        Assert.That(Run(Pressure, []).Windows, Has.Count.EqualTo(24));
    }

    [Test]
    public void PositionHoldsWithoutLimit()
    {
        var check = Run(Frequency, [At(0, 1)]);
        AssertFindings(check);
        Assert.That(check.Windows.Select(window => window.Median), Is.EqualTo(Enumerable.Repeat(1.0, 24)));
        AssertFindings(Run(Frequency with { MaxGap = 3600 }, [At(0, 1)]), (60, 120, DataStatus.Excluded, StatusReason.Gap));
    }

    [Test]
    public void PositionIsUnknownBeforeFirstSample()
    {
        AssertFindings(Run(Frequency, [At(30, 1)]), (0, 30, DataStatus.Excluded, StatusReason.Gap));
        AssertFindings(Run(Frequency, [At(2, 1)]), (0, 2, DataStatus.Excluded, StatusReason.Gap));
    }

    [TestCase("192", null, StatusReason.None)]
    [TestCase("0", DataStatus.Excluded, StatusReason.BadQuality)]
    [TestCase("64", DataStatus.Doubtful, StatusReason.UncertainQuality)]
    [TestCase("7", DataStatus.Doubtful, StatusReason.UnknownQuality)]
    [TestCase(null, null, StatusReason.None)]
    public void MapsQuality(string? code, DataStatus? status, StatusReason reason)
    {
        var series = Minutes(0, 120).Select(sample => InMinutes(sample) is >= 30 and < 70 ? sample with { Quality = code } : sample with { Quality = "192" });
        var check = Run(Pressure, series, Codes);
        AssertFindings(check, status is { } value ? [(30, 70, value, reason)] : []);
        if (status is not null)
            Assert.That(check.BadSamples[reason], Is.EqualTo(40));
    }

    [Test]
    public void UndescribedQualityHasNoEffect()
    {
        var check = Run(Pressure, Minutes(0, 120).Select(sample => sample with { Quality = InMinutes(sample) < 50 ? "0" : "192" }));
        AssertFindings(check);
        Assert.That(check.QualityCounts, Is.EquivalentTo(new Dictionary<string, long> { ["0"] = 50, ["192"] = 70 }));
    }

    [Test]
    public void MissingValuesAreNotSilence() => AssertFindings(
        Run(Pressure, Minutes(0, 120).Select(sample => InMinutes(sample) is >= 30 and < 70 ? sample with { Value = double.NaN } : sample)),
        (30, 70, DataStatus.Excluded, StatusReason.MissingValue));

    [Test]
    public void FewBadValuesMakeNoInterval()
    {
        var check = Run(Pressure, Minutes(0, 120).Select(sample =>
            InMinutes(sample) is 10 or 11 or 15 or 16 or 17 ? sample with { Value = double.NaN } : sample));
        AssertFindings(check, (15, 20, DataStatus.Excluded, StatusReason.MissingValue));
        Assert.That((check.Windows[2].Count, check.Windows[2].BadCount, check.Windows[2].Median), Is.EqualTo((5, 2, Usual)));
    }

    [Test]
    public void RangeUsesPointLimits()
    {
        var series = Minutes(0, 120).Select(sample => sample with { Value = 0 }).ToArray();
        AssertFindings(Run(Pressure, series), (0, 120, DataStatus.Excluded, StatusReason.OutOfRange));
        AssertFindings(Run(Pressure with { Min = 0 }, series));
        AssertFindings(Run(Pressure with { Max = 4e6 }, Minutes(0, 120)), (0, 120, DataStatus.Excluded, StatusReason.OutOfRange));
    }

    [Test]
    public void RangeUsesPourPointAndFlowModulus()
    {
        var temperature = Pressure with { Quantity = DataPointQuantity.Temperature, Error = 0.5 };
        AssertFindings(Run(temperature, Minutes(0, 120, 262)), (0, 120, DataStatus.Excluded, StatusReason.OutOfRange));
        AssertFindings(Run(temperature, Minutes(0, 120, 264)));
        AssertFindings(Run(VolumeFlow, Minutes(0, 120, -9)));
        AssertFindings(Run(VolumeFlow, Minutes(0, 120, -11)), (0, 120, DataStatus.Excluded, StatusReason.OutOfRange));
    }

    [TestCase(DataPointQuantity.GaugePressure, 5.6, "МПа")]
    [TestCase(DataPointQuantity.GaugePressure, 56, "бар")]
    [TestCase(DataPointQuantity.Temperature, 20, "°C")]
    [TestCase(DataPointQuantity.WorkingVolumeFlowRate, 2500, "м³/ч")]
    [TestCase(DataPointQuantity.KinematicViscosity, 12, "сСт")]
    public void SuggestsUnit(DataPointQuantity quantity, double value, string unit) =>
        Assert.That(Run(Pressure with { Quantity = quantity }, Minutes(0, 120, value)).SuggestedUnit, Does.Contain(unit));

    [Test]
    public void SuggestsNoUnitForFewOutliers() => Assert.That(
        Run(Pressure, Minutes(0, 120).Select(sample => InMinutes(sample) < 20 ? sample with { Value = 5.6 } : sample)).SuggestedUnit, Is.Null);

    [Test]
    public void SingleSpikeIsExcluded()
    {
        var check = Run(Pressure, Change(Minutes(0, 120), 32, Usual + 200_000));
        AssertFindings(check);
        Assert.That(check.BadSamples[StatusReason.Spike], Is.EqualTo(1));
        Assert.That((check.Windows[6].Max, check.Windows[6].BadCount), Is.EqualTo((Usual, 1)));
    }

    [Test]
    public void StepIsNotSpike()
    {
        // The step is also placed next to both ends, where fewer values surround it.
        foreach (var step in new[] { 1, 2, 60, 118, 119 })
            Assert.That(Run(Pressure, Minutes(0, 120).Select(sample =>
                InMinutes(sample) < step ? sample : sample with { Value = Usual + 200_000 })).BadSamples, Is.Empty, $"{step}");
    }

    [Test]
    public void RecordedOnChangeIsNotSpike()
    {
        var series = new[] { At(0, Usual), At(20, Usual + 1), At(40, Usual + 200_000), At(70, Usual), At(100, Usual + 1) };
        Assert.That(Run(Pressure with { MaxGap = 86400 }, series).BadSamples, Is.Empty);
    }

    [Test]
    public void ZeroFlowNoiseIsNotSpike()
    {
        Assert.That(Run(VolumeFlow, Change(Minutes(0, 120, 0), 32, 0.001)).BadSamples, Is.Empty);
        Assert.That(Run(VolumeFlow, Change(Minutes(0, 120, 0), 32, 0.5)).BadSamples[StatusReason.Spike], Is.EqualTo(1));
    }

    [Test]
    public void MedianIsTimeWeighted()
    {
        var burst = Enumerable.Range(0, 20).Select(i => new Sample(From.AddMinutes(4).AddSeconds(3 * i), 1, 5.2e6, null));
        var window = Run(Pressure, [At(0, Usual), .. burst]).Windows[0];
        Assert.That((window.Median, window.Min, window.Max, window.Count), Is.EqualTo((Usual, Usual, 5.2e6, 21)));
    }

    [Test]
    public void SwitchIsVisibleInWindow()
    {
        var windows = Run(Frequency, [At(0, 1), At(7, 0)]).Windows;
        Assert.That(windows.Take(3).Select(window => (window.Min, window.Max)), Is.EqualTo(new[] { (1.0, 1.0), (0.0, 1.0), (0.0, 0.0) }));
    }

    [Test]
    public void LastDuplicateWins()
    {
        var check = Run(Pressure with { MaxGap = 86400 }, [At(0, Usual), At(0, Usual), At(0, 5.1e6)]);
        Assert.That(check.Windows[0].Median, Is.EqualTo(5.1e6));
        Assert.That(check.Windows[0].Count, Is.EqualTo(1));
        Assert.That(check.ConflictingDuplicates, Is.EqualTo(1));
        Assert.That(Run(Pressure, [At(0, Usual), At(0, Usual)]).ConflictingDuplicates, Is.Zero);
    }

    [Test]
    public void FindsConstantRuns()
    {
        var series = Minutes(0, 120).Select(sample =>
            InMinutes(sample) is >= 10 and < 90 ? sample : sample with { Value = Usual + 100 * InMinutes(sample) }).ToArray();
        (DateTime, DateTime, double)[] expected = [(From.AddMinutes(10), From.AddMinutes(90), Usual)];
        Assert.That(Runs(series), Is.EqualTo(expected));
        Assert.That(Runs(series.Where(sample => InMinutes(sample) is < 30 or > 38)), Is.EqualTo(expected), "allowed silence");
        Assert.That(Run(Pressure, series.Where(sample => InMinutes(sample) is < 40 or > 60)).ConstantRuns, Is.Empty, "gap");
        Assert.That(Run(Pressure, Minutes(0, 60)).ConstantRuns, Has.Count.EqualTo(1), "the last value acts for max_gap");

        IEnumerable<(DateTime, DateTime, double)> Runs(IEnumerable<Sample> samples) =>
            Run(Pressure, samples).ConstantRuns.Select(run => (run.From, run.To, run.Value));
    }

    [Test]
    public void WindowsAreAlignedToUtcDay()
    {
        var check = new PointCheck(Pressure, ValueRange.Of(Pressure, StationDescription()), ArchiveSettings.Default, null, From.AddMinutes(2));
        foreach (var sample in Minutes(2, 12))
            check.Add(sample);
        check.Complete(From.AddMinutes(12));
        Assert.That(check.Windows.Select(window => (InMinutes(window.Start), window.Count)), Is.EqualTo(new[] { (0.0, 3), (5.0, 5), (10.0, 2) }));
    }

    private static PointCheck Run(DataPointDescription point, IEnumerable<Sample> series, QualityCodes? codes = null)
    {
        var check = new PointCheck(point, ValueRange.Of(point, StationDescription()), ArchiveSettings.Default with { Quality = codes }, null, From);
        foreach (var sample in series)
            check.Add(sample);
        check.Complete(To);
        return check;
    }

    private static void AssertFindings(PointCheck check, params (double From, double To, DataStatus Status, StatusReason Reason)[] expected) =>
        Assert.That(check.Findings.Select(item => (InMinutes(item.From), InMinutes(item.To), item.Status, item.Reason)), Is.EqualTo(expected));

    private static IEnumerable<Sample> Minutes(int from, int to, double value = Usual) =>
        Enumerable.Range(from, to - from).Select(minute => At(minute, value));

    private static IEnumerable<Sample> Change(IEnumerable<Sample> series, int minute, double value) =>
        series.Select(sample => InMinutes(sample) == minute ? sample with { Value = value } : sample);

    private static Sample At(double minute, double value) => new(From.AddMinutes(minute), 1, value, null);

    private static double InMinutes(Sample sample) => InMinutes(sample.Time);

    private static double InMinutes(DateTime time) => (time - From).TotalMinutes;
}
