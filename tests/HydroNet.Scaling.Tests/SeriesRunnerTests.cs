using System.Diagnostics;
using System.Text.Json;
using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Networks;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

[Platform(Exclude = "Win")] // Fake child processes are /bin/sh scripts.
public class SeriesRunnerTests
{
    private const long NoMemoryLimit = long.MaxValue;

    private static RunSpec Spec(int size, string series = "synthetic", bool batches = false) =>
        new(series, "synthetic", size, 500, batches, 1, 120, 1);

    private static RunResult Result(RunSpec spec, double step, StageTimes? stages = null) => new(spec,
        new NetworkStats(1, 2, 3, 4, 5, 6, 7, 8), 100, step * 2, 9, step * 3, step, step * 4, 2, 3, 10, 11, 12,
        stages, stages is not null, step * 5, step * 6, "ABC");

    private static Process Shell(string script, string argument = "")
    {
        var info = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var value in new[] { "-c", script, "sh", argument })
            info.ArgumentList.Add(value);
        return Process.Start(info)!;
    }

    private static Process Print(RunResult result) =>
        Shell("printf '%s\\n' \"$1\"", JsonSerializer.Serialize(result));

    private static Process Hang() => Shell("exec sleep 30");

    private static SeriesRunner Runner(Func<RunSpec, int, Process> start, double perPoint = 10, double total = 60,
        long memory = NoMemoryLimit) =>
        new(TimeSpan.FromSeconds(perPoint), TimeSpan.FromSeconds(total), memory, start);

    [Test]
    public void TimeoutSkipsPointAndLargerOnes()
    {
        var started = new List<int>();
        var runner = Runner((spec, _) =>
        {
            started.Add(spec.Size);
            return spec.Size == 2 ? Hang() : Print(Result(spec, 1));
        }, perPoint: 2);

        var outcomes = runner.Run([Spec(1), Spec(2), Spec(4), Spec(1, "grid")], repeats: 1);

        Assert.Multiple(() =>
        {
            Assert.That(outcomes[0].Median, Is.Not.Null);
            Assert.That(outcomes[0].SkipReason, Is.Null);
            Assert.That(outcomes[1].Median, Is.Null);
            Assert.That(outcomes[1].SkipReason, Is.EqualTo("timeout"));
            Assert.That(outcomes[2].SkipReason, Is.EqualTo("skipped after larger point failed"));
            Assert.That(outcomes[3].SkipReason, Is.Null, "another series continues");
            Assert.That(started, Is.EqualTo(new[] { 1, 2, 1 }));
        });
    }

    [Test]
    public void PerPointBudgetCoversAllRepeats()
    {
        var runner = Runner((spec, _) => Shell("sleep 0.8; printf '%s\\n' \"$1\"",
            JsonSerializer.Serialize(Result(spec, 1))), perPoint: 2);

        var outcomes = runner.Run([Spec(1)], repeats: 5);

        Assert.That(outcomes[0].SkipReason, Is.EqualTo("timeout"));
    }

    [Test]
    public void TotalBudgetStopsRemainingSeries()
    {
        var runner = Runner((spec, _) => spec.Size == 2 ? Hang() : Print(Result(spec, 1)), total: 3);

        var first = runner.Run([Spec(1), Spec(2), Spec(4)], repeats: 1);
        var second = runner.Run([Spec(1, "grid"), Spec(2, "grid")], repeats: 1);

        Assert.Multiple(() =>
        {
            Assert.That(first[0].SkipReason, Is.Null);
            Assert.That(first[1].SkipReason, Is.EqualTo("budget exhausted"));
            Assert.That(first[2].SkipReason, Is.EqualTo("budget exhausted"));
            Assert.That(second.Select(o => o.SkipReason), Is.All.EqualTo("budget exhausted"));
        });
    }

    [Test]
    public void MemoryLimitSkipsPoint()
    {
        var runner = Runner((_, _) => Hang(), memory: 1);

        var outcomes = runner.Run([Spec(1), Spec(2)], repeats: 1);

        Assert.That(outcomes.Select(o => o.SkipReason),
            Is.EqualTo(new[] { "memory", "skipped after larger point failed" }));
    }

    [Test]
    public void ChildErrorIsRecordedWithFirstLine()
    {
        var runner = Runner((_, _) => Shell("printf 'no convergence\\ndetails\\n' >&2; exit 1"));

        var outcomes = runner.Run([Spec(1), Spec(2)], repeats: 3);

        Assert.That(outcomes.Select(o => o.SkipReason),
            Is.EqualTo(new[] { "error: no convergence", "skipped after larger point failed" }));
    }

    [Test]
    public void BatchSpecsRun()
    {
        var runner = Runner((spec, _) => Print(Result(spec, 1)));

        var outcomes = runner.Run([Spec(1, "batches", true), Spec(2, "batches", true)], repeats: 1);

        Assert.That(outcomes.Select(o => o.SkipReason), Is.All.Null);
    }

    [Test]
    public void FailureSkipsLargerPointsOfTheSameNetworkOnly()
    {
        var runner = Runner((spec, _) => spec.Network == "druzhba"
            ? Shell("echo boom >&2; exit 1")
            : Print(Result(spec, 1)));
        var druzhba = Spec(1, "batches", true) with { Network = "druzhba" };

        var outcomes = runner.Run([druzhba, druzhba with { Size = 2 }, Spec(1, "batches", true)], repeats: 1);

        Assert.That(outcomes.Select(o => o.SkipReason),
            Is.EqualTo(new[] { "error: boom", "skipped after larger point failed", null }));
    }

    [Test]
    public void ThreadsFailureDoesNotSkipOtherThreadCounts()
    {
        var runner = Runner((spec, _) => spec.Threads == 4 ? Shell("echo boom >&2; exit 1") : Print(Result(spec, 1)));

        var outcomes = runner.Run(new[] { 1, 4, 6 }.Select(threads => Spec(1, "threads") with { Threads = threads }),
            repeats: 1);

        Assert.That(outcomes.Select(o => o.SkipReason), Is.EqualTo(new[] { null, "error: boom", null }));
    }

    [Test]
    public void MedianOfThreeRepeats()
    {
        double[] values = [5, 1, 3];
        StageTimes Stages(double v) => new(v, v * 2, v * 3, v * 4, v * 5, v * 6, v * 7, v * 8, v * 9, v * 10,
            v * 11, v * 12);
        var runner = Runner((spec, repeat) => Print(Result(spec, values[repeat], Stages(values[repeat]))));

        var median = runner.Run([Spec(1)], repeats: 3)[0].Median!;

        Assert.Multiple(() =>
        {
            Assert.That(median.PublicStepMsPerModelSecond, Is.EqualTo(3));
            Assert.That(median.SteadyMs, Is.EqualTo(6));
            Assert.That(median.Stages, Is.EqualTo(Stages(3)));
            Assert.That(median.StagesValid, Is.True);
            Assert.That(runner.Raw, Has.Count.EqualTo(3));
        });
    }

    [Test]
    public void CsvQuotesSkipReason()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Csv.Write(directory, [(0, Result(Spec(1), 1.5))],
                [new PointOutcome(Spec(1), Result(Spec(1), 1.5), null),
                 new PointOutcome(Spec(2), null, "error: a, \"b\"")]);

            var raw = File.ReadAllLines(Path.Combine(directory, "raw.csv"));
            var summary = File.ReadAllLines(Path.Combine(directory, "summary.csv"));
            Assert.Multiple(() =>
            {
                Assert.That(raw, Has.Length.EqualTo(2));
                Assert.That(summary, Has.Length.EqualTo(3));
                Assert.That(summary[1], Does.Contain(",1.5,"));
                Assert.That(summary[2], Does.EndWith("\"error: a, \"\"b\"\"\","));
                Assert.That(summary[1].Split(',').Length, Is.EqualTo(summary[0].Split(',').Length));
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void PointModeRunsSmallNetwork()
    {
        var result = PointRunner.Run(new RunSpec("druzhba", "druzhba", 1, 2000, false, 1, 20, 1));

        TestContext.Out.WriteLine(result);
        var t = result.Stages!;
        // StagesValid also requires the stage sum within 5 % of the public step, which is timing noise on a 20 s
        // interval; the ratio is only logged, and the fields of the stage driver must equal those of the public step.
        TestContext.Out.WriteLine("ratio " + (t.PrepareMs + t.HydraulicMs + t.CompleteMs + t.WriteMs +
            t.TransportMs + t.SnapshotMs) / (result.PublicStepMsPerModelSecond * 20));
        Assert.Multiple(() =>
        {
            Assert.That(result.Checksum, Is.Not.Empty);
            Assert.That(result.StageChecksum, Is.EqualTo(result.Checksum));
            Assert.That(result.SteadyIterations, Is.Positive);
            Assert.That(result.NewtonPerInnerStep, Is.Positive);
            Assert.That(result.Points, Is.Positive);
            Assert.That(result.PeakWorkingSetMb, Is.Positive);
            Assert.That(result.AllocatedBytesPerModelSecond, Is.Positive);
        });
    }
}
