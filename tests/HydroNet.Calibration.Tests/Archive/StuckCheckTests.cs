using HydroNet.Calibration.Archive;
using HydroNet.Projects.Description;
using NUnit.Framework;

namespace HydroNet.Calibration.Tests.Archive;

public class StuckCheckTests
{
    private static readonly DateTime From = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DataPointDescription Pressure =
        new(1, new DataPointLocation.AtNode(1), DataPointQuantity.GaugePressure, 15_000, false);
    private static readonly DataPointDescription Flow =
        new(9, new DataPointLocation.OnArc(1), DataPointQuantity.WorkingVolumeFlowRate, 0.005, true);
    private static readonly ConstantRun Run = new(From.AddMinutes(10), From.AddMinutes(90), 5e6);

    [Test]
    public void TwoShiftedNeighborsExclude()
    {
        var found = Find(Pressure, Run, Shifted(2), Shifted(3), Still(4)).Single();
        Assert.That((found.From, found.To, found.Status, found.Reason), Is.EqualTo((Run.From, Run.To, DataStatus.Excluded, StatusReason.Stuck)));
        Assert.That(found.Evidence, Is.EqualTo(new[] { 2, 3 }));
    }

    [Test]
    public void OneShiftedNeighborIsNotProof()
    {
        var found = Find(Pressure, Run, Shifted(2), Still(3)).Single();
        Assert.That(found.Status, Is.EqualTo(DataStatus.Doubtful));
        Assert.That(found.Evidence, Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public void NoNeighborsMakeDoubt() => Assert.That(Find(Pressure, Run).Single().Status, Is.EqualTo(DataStatus.Doubtful));

    [Test]
    public void StillNeighborsConfirmSteadyRegime() => Assert.That(Find(Pressure, Run, Still(2)), Is.Empty);

    [Test]
    public void SilentNeighborCountsAsAbsent() =>
        Assert.That(Find(Pressure, Run, Neighbor(2, _ => double.NaN)).Single().Status, Is.EqualTo(DataStatus.Doubtful));

    [Test]
    public void ShiftOutsideRunDoesNotCount() =>
        Assert.That(Find(Pressure, Run, Neighbor(2, minute => minute is < 10 or >= 90 ? 6e6 : 5e6), Still(3)), Is.Empty);

    [Test]
    public void ShiftWithinErrorDoesNotCount() =>
        Assert.That(Find(Pressure, Run, Neighbor(2, minute => minute < 50 ? 5e6 : 5e6 + 44_000)), Is.Empty);

    [Test]
    public void SmallShiftOfFlowNearZeroDoesNotCount() => Assert.That(StuckCheck.Find(Pressure, [Run],
        [(Flow, Windows(minute => minute < 50 ? 0 : 0.009))], new CheckThresholds()), Is.Empty);

    [Test]
    public void ZeroFlowIsOnlyDoubtful()
    {
        Assert.That(Find(Flow, Run with { Value = 0 }, Shifted(2), Shifted(3)).Single().Status, Is.EqualTo(DataStatus.Doubtful));
        Assert.That(Find(Flow, Run with { Value = -0.0003 }, Shifted(2), Shifted(3)).Single().Status, Is.EqualTo(DataStatus.Doubtful));
        Assert.That(Find(Flow, Run with { Value = 0.7 }, Shifted(2), Shifted(3)).Single().Status, Is.EqualTo(DataStatus.Excluded));
    }

    [TestCase(DataPointQuantity.Temperature)]
    [TestCase(DataPointQuantity.Density)]
    [TestCase(DataPointQuantity.KinematicViscosity)]
    public void BatchPropertiesAreOnlyDoubtful(DataPointQuantity quantity) => Assert.That(
        Find(Pressure with { Quantity = quantity }, Run, Shifted(2), Shifted(3)).Single().Status, Is.EqualTo(DataStatus.Doubtful));

    [Test]
    public void PositionsAreNeverStuck() =>
        Assert.That(Find(Pressure with { Quantity = DataPointQuantity.Frequency }, Run, Shifted(2), Shifted(3)), Is.Empty);

    private static List<StatusInterval> Find(DataPointDescription point, ConstantRun run,
        params (DataPointDescription, IReadOnlyList<WindowSummary>)[] neighbors) =>
        StuckCheck.Find(point, [run], neighbors, new CheckThresholds());

    private static (DataPointDescription, IReadOnlyList<WindowSummary>) Shifted(long id) =>
        Neighbor(id, minute => minute < 50 ? 5e6 : 5e6 + 46_000);

    private static (DataPointDescription, IReadOnlyList<WindowSummary>) Still(long id) => Neighbor(id, _ => 5e6);

    private static (DataPointDescription, IReadOnlyList<WindowSummary>) Neighbor(long id, Func<int, double> median) =>
        (Pressure with { Id = id }, Windows(median));

    private static IReadOnlyList<WindowSummary> Windows(Func<int, double> median) => [.. Enumerable.Range(0, 24).Select(i =>
        new WindowSummary(From.AddMinutes(5 * i), median(5 * i), median(5 * i), median(5 * i), 5, 0))];
}
