using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Report;

const int Repeats = 3;
const int Seed = 1;
const double Dx = 500;
const long MemoryBytes = 24L << 30;
const string Usage = """
    Usage:
      HydroNet.Scaling <druzhba|synthetic|grid|batches|threads|all> [--out <dir>] [--max-size <points>]
      HydroNet.Scaling report [--out <dir>]
      HydroNet.Scaling check <druzhba|synthetic> <level|scale>
      HydroNet.Scaling starts <scale>
      HydroNet.Scaling --point <RunSpec json>
    """;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

try
{
    return args switch
    {
        ["--point", var json] => Point(json),
        ["check", var network, var size] => Check(network, int.Parse(size)),
        ["starts", var scale] => Starts(int.Parse(scale)),
        ["report", .. var options] => Report(options),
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

// Steady solves of 40 synthetic networks from six initial flows; exit code 1 if any of them fails.
static int Starts(int scale)
{
    const int seeds = 40;
    var failed = false;
    foreach (var result in ColdStarts.Run(scale, seeds))
    {
        Console.WriteLine($"start {result.Start} kg/s: failures {result.Failures}/{seeds}, iterations mean " +
                          $"{result.MeanIterations:F1}, max {result.MaxIterations}");
        failed |= result.Failures > 0;
    }

    return failed ? 1 : 0;
}

// Rebuilds report.md from raw.csv/summary.csv without running points; the environment section describes this machine.
static int Report(string[] options)
{
    var output = Path.Combine("docs", "research", $"scaling-{DateTime.Now:yyyy-MM-dd}");
    switch (options)
    {
        case []: break;
        case ["--out", var directory]: output = directory; break;
        default: return Fail(Usage);
    }

    var (_, outcomes) = Csv.Read(output);
    if (outcomes.Count == 0)
        return Fail($"No summary.csv in {Path.GetFullPath(output)}.");
    ReportWriter.Write(output, outcomes, DescribeEnvironment());
    Console.WriteLine($"Report: {Path.GetFullPath(Path.Combine(output, "report.md"))}");
    return 0;
}

static int Series(string name, string[] options)
{
    if (name != "all" && !SeriesPlan.All.Contains(name))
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

    // Read before anything runs: rows of series not run now are kept.
    var previous = Csv.Read(output);
    var environment = DescribeEnvironment();
    var outcomes = new List<PointOutcome>();
    SeriesRunner runner = null!;

    void Save()
    {
        var (raw, merged) = Csv.Merge(previous, runner.Raw, outcomes, environment.Commit);
        Csv.Write(output, raw, merged);
        ReportWriter.Write(output, merged, environment);
    }

    void Complete(PointOutcome outcome)
    {
        outcomes.Add(outcome);
        Save();
        var s = outcome.Spec;
        Console.WriteLine($"{s.Series} {s.Network} size={s.Size} dx={s.Dx} threads={s.Threads}: " +
                          (outcome.Median is { } m
                              ? $"points={m.Points} step={m.PublicStepMsPerModelSecond:F3} ms/s " +
                                $"ns/point={m.NsPerPointUpdate:F1} steady={m.SteadyMs:F0} ms " +
                                $"stagesValid={m.StagesValid} peak={m.PeakWorkingSetMb:F0} MB"
                              : $"skipped: {outcome.SkipReason}"));
    }

    runner = new SeriesRunner(TimeSpan.FromMinutes(15), TimeSpan.FromHours(3), MemoryBytes, StartChild)
    {
        // Rewritten after every point, so an interrupted run keeps what it has measured.
        PointCompleted = Complete
    };

    foreach (var series in name == "all" ? SeriesPlan.All : [name])
    {
        var (specs, failed) = SeriesPlan.Create(series, maxSize, outcomes, PointRunner.CountPoints);
        foreach (var outcome in failed)
            Complete(outcome);
        runner.Run(specs, Repeats);
    }

    Save();
    Console.WriteLine($"Results: {Path.GetFullPath(output)}");
    return 0;
}

static EnvironmentInfo DescribeEnvironment()
{
    var commit = Read("git", "rev-parse", "--short", "HEAD") ?? "unknown";
    if (Read("git", "status", "--porcelain", "--untracked-files=no") is not null)
        commit += " (dirty)";
    var cpu = OperatingSystem.IsMacOS() ? Read("sysctl", "-n", "machdep.cpu.brand_string")
        : File.Exists("/proc/cpuinfo")
            ? File.ReadLines("/proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name"))
                ?.Split(':', 2)[^1].Trim()
            : Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
    return new EnvironmentInfo(commit, cpu ?? RuntimeInformation.ProcessArchitecture.ToString(),
        RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription, Environment.ProcessorCount);

    // The first line the command prints; null if it prints nothing or cannot be run.
    static string? Read(string command, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(command, arguments)
                { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var error = process.StandardError.ReadToEndAsync();
            var line = process.StandardOutput.ReadToEnd().Split('\n')[0].Trim();
            process.WaitForExit();
            error.Wait();
            return process.ExitCode == 0 && line.Length > 0 ? line : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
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
