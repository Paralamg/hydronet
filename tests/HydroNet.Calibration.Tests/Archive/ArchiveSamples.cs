using System.Runtime.CompilerServices;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects;
using HydroNet.Projects.Description;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Calibration.Tests.Archive;

/// <summary>Fictional archive of a station: pressures 1–3 along the line and the pump frequency 4.</summary>
internal static class ArchiveSamples
{
    public static readonly DateTime From = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), To = From.AddHours(3);

    public static PipelineProject Project() => new(StationDescription() with
    {
        DataPoints =
        [
            Pressure(1, Discharge), Pressure(2, Middle, "PT-2"), Pressure(3, End),
            new(4, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false)
        ]
    }, [WinterRegime()]);

    /// <summary>One sample a minute with a slow drift of all pressures; the pump is recorded once.</summary>
    public static IEnumerable<Sample> Drift()
    {
        yield return new Sample(From, 4, 1, null);
        for (var minute = 0; minute < 180; minute++)
            for (var point = 1; point <= 3; point++)
                yield return new Sample(From.AddMinutes(minute), point, 6e6 - point * 1e6 + 2000 * minute, null);
    }

    public static double Minute(this DateTime time) => (time - From).TotalMinutes;

    private static DataPointDescription Pressure(long id, long node, string? name = null) =>
        new(id, new DataPointLocation.AtNode(node), DataPointQuantity.GaugePressure, 15_000, false, name);
}

/// <summary>Measurements kept in memory.</summary>
internal sealed class ListSource(IEnumerable<Sample> samples) : IMeasurementSource
{
    public async IAsyncEnumerable<Sample> ReadAsync(DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken token)
    {
        await Task.Yield();
        foreach (var sample in samples)
        {
            token.ThrowIfCancellationRequested();
            if (!(sample.Time < from) && !(sample.Time >= to))
                yield return sample;
        }
    }
}
