using System.Buffers.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using HydroNet.Calibration.Archive;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects;
using HydroNet.Projects.Description;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Calibration.Tests.Archive;

/// <summary>Time and memory for a month of 50 points. Run in Release; the file of 75 million rows takes about 3 GB.</summary>
[Explicit]
public class ArchiveScaleTests
{
    private const int PointCount = 50;

    private static readonly DateTime From = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), To = From.AddDays(31);

    [TestCase(7_500_000)]
    [TestCase(75_000_000)]
    public Task GeneratedSamples(int count) => Measure(new Generator(count), count);

    [TestCase(7_500_000)]
    [TestCase(75_000_000)]
    public async Task CsvFile(int count)
    {
        var path = Path.GetTempFileName();
        try
        {
            Write(path, count);
            TestContext.Out.WriteLine($"file: {new FileInfo(path).Length / 1e9:F2} GB");
            await Measure(new CsvMeasurementSource(path), count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task Measure(IMeasurementSource source, int count)
    {
        var project = Project();
        GC.Collect();
        var peak = new Peak();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        var result = await ArchiveCheck.RunAsync(project, source, From, To, progress: peak);
        watch.Stop();
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        Assert.That(result.SampleCount, Is.EqualTo(count));
        Assert.That(result.Points.SelectMany(point => point.Findings), Is.Empty);
        TestContext.Out.WriteLine($"{source.GetType().Name}, {count / 1e6} M samples: {watch.Elapsed.TotalSeconds:F1} s, " +
            $"{watch.Elapsed.TotalNanoseconds / count:F0} ns and {(double)allocated / count:F2} bytes per sample, peak {peak.Bytes / 1e6:F0} MB");
    }

    /// <summary>Slowly changing pressures with noise, all points in turn.</summary>
    private static Sample Create(long index, int count) => new(From.AddTicks((To - From).Ticks / count * index), index % PointCount + 1,
        4e6 + 5e5 * Math.Sin(index * 20.0 / count) + index * 7919 % 101 * 50, "192");

    private static void Write(string path, int count)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        file.Write("time;data_point;value;quality\n"u8);
        Span<byte> line = stackalloc byte[128];
        for (var i = 0L; i < count; i++)
        {
            var sample = Create(i, count);
            Utf8Formatter.TryFormat(sample.Time, line, out var length, 'O');
            line[length++] = (byte)';';
            Utf8Formatter.TryFormat(sample.DataPoint, line[length..], out var written);
            line[length += written] = (byte)';';
            Utf8Formatter.TryFormat((long)sample.Value, line[++length..], out written);
            length += written;
            length += Encoding.ASCII.GetBytes(";192\n", line[length..]);
            file.Write(line[..length]);
        }
    }

    private static PipelineProject Project()
    {
        var station = StationDescription();
        // A chain of nodes parallel to the main pipe: every point has its own node and two neighbours.
        var nodes = Enumerable.Range(100, PointCount).ToArray();
        return new PipelineProject(station with
        {
            Nodes = [.. station.Nodes, .. nodes.Select(node => new NodeDescription(node))],
            Equipment = [.. station.Equipment, .. nodes.Select(node => new ResistanceDescription(node + 1000, node == 100 ? Middle : node - 1, node, 1, 1))],
            DataPoints = [.. nodes.Select(node => new DataPointDescription(node - 99, new DataPointLocation.AtNode(node),
                DataPointQuantity.GaugePressure, 15_000, false))]
        }, [WinterRegime()]);
    }

    private sealed class Generator(int count) : IMeasurementSource
    {
#pragma warning disable CS1998 // The samples are ready at once.
        public async IAsyncEnumerable<Sample> ReadAsync(DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken token)
        {
            for (var i = 0L; i < count; i++)
                yield return Create(i, count);
        }
#pragma warning restore CS1998
    }

    private sealed class Peak : IProgress<ArchiveProgress>
    {
        public long Bytes { get; private set; }

        public void Report(ArchiveProgress value) => Bytes = Math.Max(Bytes, GC.GetTotalMemory(false));
    }
}
