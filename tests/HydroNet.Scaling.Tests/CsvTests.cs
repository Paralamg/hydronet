using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Networks;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class CsvTests
{
    private string _directory = null!;

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory().FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, true);

    private static RunResult Result(string series, int size, bool stages = true) => new(
        new RunSpec(series, "synthetic", size, 500, false, 1, 120, 1), new NetworkStats(1, 2, 3, 4, 5, 6, 7, 8.5),
        100, 1.0 / 3, 9, 2, 3, 4, 5, 6, 10, 11, 12,
        stages ? new StageTimes(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12) : null, stages, 13, 14, "ABC");

    private static PointOutcome Measured(string series, int size, bool stages = true)
    {
        var result = Result(series, size, stages);
        return new PointOutcome(result.Spec, result, null);
    }

    [Test]
    public void ReadReturnsWhatWasWritten()
    {
        PointOutcome[] outcomes =
        [
            Measured("synthetic", 1), Measured("threads", 1, stages: false),
            new(Result("synthetic", 2).Spec, null, "error: a, \"b\"")
        ];
        Csv.Write(_directory, [(0, Result("synthetic", 1)), (1, Result("synthetic", 1))], outcomes);

        var (raw, read) = Csv.Read(_directory);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(outcomes));
            Assert.That(raw, Is.EqualTo(new[] { (0, Result("synthetic", 1)), (1, Result("synthetic", 1)) }));
        });
    }

    [Test]
    public void ReadOfEmptyDirectoryIsEmpty()
    {
        var (raw, outcomes) = Csv.Read(_directory);

        Assert.Multiple(() =>
        {
            Assert.That(raw, Is.Empty);
            Assert.That(outcomes, Is.Empty);
        });
    }

    [Test]
    public void ReadRejectsForeignFile()
    {
        File.WriteAllLines(Path.Combine(_directory, "summary.csv"), ["series,network", "a,b"]);

        Assert.That(() => Csv.Read(_directory), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void MergeReplacesOnlyRerunSeries()
    {
        var previous = (
            Raw: (IReadOnlyList<(int Repeat, RunResult Result)>)
                [(0, Result("druzhba", 1)), (0, Result("synthetic", 1)), (0, Result("synthetic", 2))],
            Outcomes: (IReadOnlyList<PointOutcome>)
                [Measured("druzhba", 1), Measured("synthetic", 1), Measured("synthetic", 2)]);

        var (raw, outcomes) = Csv.Merge(previous, [(0, Result("synthetic", 4))], [Measured("synthetic", 4)], "new");

        Assert.Multiple(() =>
        {
            Assert.That(outcomes.Select(o => (o.Spec.Series, o.Spec.Size)),
                Is.EqualTo(new[] { ("druzhba", 1), ("synthetic", 4) }));
            Assert.That(raw.Select(r => (r.Result.Spec.Series, r.Result.Spec.Size)),
                Is.EqualTo(new[] { ("druzhba", 1), ("synthetic", 4) }));
        });
    }

    // Kept rows keep the commit they were measured at; new rows, their medians and skipped points get the current one.
    [Test]
    public void MergeStampsOnlyNewRowsWithCommit()
    {
        var old = Result("druzhba", 1) with { Commit = "old" };
        var previous = (
            Raw: (IReadOnlyList<(int Repeat, RunResult Result)>)[(0, old)],
            Outcomes: (IReadOnlyList<PointOutcome>)[new PointOutcome(old.Spec, old, null) { Commit = "old" }]);
        var skipped = new PointOutcome(Result("synthetic", 2).Spec, null, "timeout");

        var (raw, outcomes) = Csv.Merge(previous, [(0, Result("synthetic", 1))], [Measured("synthetic", 1), skipped],
            "new");

        Assert.Multiple(() =>
        {
            Assert.That(raw.Select(r => r.Result.Commit), Is.EqualTo(new[] { "old", "new" }));
            Assert.That(outcomes.Select(o => o.Commit), Is.EqualTo(new[] { "old", "new", "new" }));
            Assert.That(outcomes.Select(o => o.Median?.Commit), Is.EqualTo(new[] { "old", "new", null }));
        });
    }

    [Test]
    public void CommitSurvivesWriteAndRead()
    {
        var result = Result("synthetic", 1) with { Commit = "abc1234" };
        PointOutcome[] outcomes =
        [
            new PointOutcome(result.Spec, result, null) { Commit = "abc1234" },
            new PointOutcome(Result("synthetic", 2).Spec, null, "timeout") { Commit = "abc1234" }
        ];
        Csv.Write(_directory, [(0, result)], outcomes);

        var (raw, read) = Csv.Read(_directory);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(outcomes));
            Assert.That(raw.Single().Result.Commit, Is.EqualTo("abc1234"));
            Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
        });
    }

    // Files written before the commit column are still read; their rows have an empty commit.
    [Test]
    public void ReadAcceptsFilesWithoutCommitColumn()
    {
        Csv.Write(_directory, [(0, Result("synthetic", 1))], [Measured("synthetic", 1)]);
        foreach (var name in new[] { "raw.csv", "summary.csv" })
        {
            var path = Path.Combine(_directory, name);
            var lines = File.ReadAllLines(path);
            Assert.That(lines[0], Does.EndWith(",commit"));
            File.WriteAllLines(path, lines.Select(line => line[..line.LastIndexOf(',')]));
        }

        var (raw, read) = Csv.Read(_directory);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(new[] { Measured("synthetic", 1) }));
            Assert.That(raw.Single().Result, Is.EqualTo(Result("synthetic", 1)));
            Assert.That(read.Single().Commit, Is.Empty);
        });
    }
}
