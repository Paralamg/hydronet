using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HydroNet.Scaling.Measure;

const int Repeats = 3;
const int Seed = 1;
const double Dx = 500;
const long MaxSyntheticPoints = 2_000_000;
const long MemoryBytes = 24L << 30;
const string Usage = """
    Usage:
      HydroNet.Scaling <druzhba|synthetic|grid|batches|threads|all> [--out <dir>] [--max-size <points>]
      HydroNet.Scaling check <druzhba|synthetic> <level|scale>
      HydroNet.Scaling --point <RunSpec json>
    """;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

try
{
    return args switch
    {
        ["--point", var json] => Point(json),
        ["check", var network, var size] => Check(network, int.Parse(size)),
        [var series, .. var options] => Series(series, options),
        _ => Fail(Usage)
    };
}
catch (Exception exception)
{
    // The parent reads the first line of stderr as the skip reason.
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine(exception);
    return 1;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

static int Point(string json)
{
    var spec = JsonSerializer.Deserialize<RunSpec>(json)!;
    Console.WriteLine(JsonSerializer.Serialize(PointRunner.Run(spec)));
    return 0;
}

static int Check(string name, int size)
{
    var network = PointRunner.Build(new RunSpec("check", name, size, Dx, false, 1, 0, Seed));
    var watch = Stopwatch.StartNew();
    Scenario.SolveSteady(network);
    var pressures = network.Graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure).ToArray();
    Console.WriteLine(network.Stats);
    Console.WriteLine($"steady {watch.Elapsed.TotalMilliseconds:F0} ms, pressure " +
                      $"{pressures.Min() / 1e6:F3} .. {pressures.Max() / 1e6:F3} MPa");
    return 0;
}

static int Series(string name, string[] options)
{
    string[] all = ["druzhba", "synthetic", "grid", "batches", SeriesRunner.ThreadsSeries];
    if (name != "all" && !all.Contains(name))
        return Fail(Usage);

    var output = Path.Combine("docs", "research", $"scaling-{DateTime.Now:yyyy-MM-dd}");
    long? maxSize = null;
    for (var i = 0; i < options.Length; i += 2)
    {
        if (i + 1 == options.Length)
            return Fail(Usage);
        switch (options[i])
        {
            case "--out": output = options[i + 1]; break;
            case "--max-size": maxSize = long.Parse(options[i + 1]); break;
            default: return Fail(Usage);
        }
    }

    var outcomes = new List<PointOutcome>();
    SeriesRunner runner = null!;
    runner = new SeriesRunner(TimeSpan.FromMinutes(15), TimeSpan.FromHours(3), MemoryBytes, StartChild)
    {
        // Rewritten after every point, so an interrupted run keeps what it has measured.
        PointCompleted = outcome =>
        {
            outcomes.Add(outcome);
            Csv.Write(output, runner.Raw, outcomes);
            var s = outcome.Spec;
            Console.WriteLine($"{s.Series} {s.Network} size={s.Size} dx={s.Dx} threads={s.Threads}: " +
                              (outcome.Median is { } m
                                  ? $"points={m.Points} step={m.PublicStepMsPerModelSecond:F3} ms/s " +
                                    $"ns/point={m.NsPerPointUpdate:F1} steady={m.SteadyMs:F0} ms " +
                                    $"stagesValid={m.StagesValid} peak={m.PeakWorkingSetMb:F0} MB"
                                  : $"skipped: {outcome.SkipReason}"));
        }
    };

    foreach (var series in name == "all" ? all : [name])
        runner.Run(Specs(series, maxSize, outcomes), Repeats);

    Csv.Write(output, runner.Raw, outcomes);
    Console.WriteLine($"Results: {Path.GetFullPath(output)}");
    return 0;
}

static List<RunSpec> Specs(string series, long? maxSize, IReadOnlyList<PointOutcome> measured)
{
    var specs = series switch
    {
        "druzhba" => Enumerable.Range(1, 4).Select(level => new RunSpec(series, "druzhba", level, Dx, false, 1, 120, Seed)),
        "synthetic" => SyntheticScales(maxSize).Select(s => new RunSpec(series, "synthetic", s, Dx, false, 1, 120, Seed)),
        "batches" => SyntheticScales(maxSize).Select(s => new RunSpec(series, "synthetic", s, Dx, true, 1, 600, Seed)),
        "grid" => new double[] { 1000, 500, 250, 125 }.Select(dx => new RunSpec(series, "druzhba", 4, dx, false, 1, 60, Seed)),
        _ => ThreadSpecs(maxSize, measured)
    };
    // The synthetic scales are already limited; batches points are never run.
    if (maxSize is { } limit && series is "druzhba" or "grid")
        specs = specs.Where(spec => PointRunner.CountPoints(spec) <= limit);
    return specs.ToList();
}

// s = 1, 2, 4, ... while the network has at most maxSize points; the point count is linear in s.
static List<int> SyntheticScales(long? maxSize)
{
    var unit = PointRunner.CountPoints(new RunSpec("synthetic", "synthetic", 1, Dx, false, 1, 0, Seed));
    var scales = new List<int>();
    for (var s = 1; s * unit <= (maxSize ?? MaxSyntheticPoints); s *= 2)
        scales.Add(s);
    return scales;
}

// The largest measured synthetic network; run on its own, the series takes the largest one within the limit.
static IEnumerable<RunSpec> ThreadSpecs(long? maxSize, IReadOnlyList<PointOutcome> measured)
{
    var synthetic = measured.Where(o => o.Spec.Series == "synthetic").ToList();
    var size = synthetic.Count > 0
        ? synthetic.Where(o => o.Median is not null).Select(o => o.Spec.Size).DefaultIfEmpty(1).Max()
        : SyntheticScales(maxSize).DefaultIfEmpty(0).Max();
    return size == 0
        ? []
        : new[] { 1, 4, 6 }.Select(threads =>
            new RunSpec(SeriesRunner.ThreadsSeries, "synthetic", size, Dx, false, threads, 60, Seed));
}

// The same executable in the single-point mode.
static Process StartChild(RunSpec spec, int repeat)
{
    var host = Environment.ProcessPath!;
    var info = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
    if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        info.ArgumentList.Add(typeof(PointRunner).Assembly.Location);
    info.ArgumentList.Add("--point");
    info.ArgumentList.Add(JsonSerializer.Serialize(spec));
    return Process.Start(info)!;
}
