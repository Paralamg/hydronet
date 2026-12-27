using HydroNet.Projects.Description;

namespace HydroNet.Calibration.Archive;

/// <summary>Possible values of a data point in SI.</summary>
internal readonly record struct ValueRange(double Min, double Max)
{
    private const double KelvinOffset = 273.15;

    public bool Contains(double value) => value >= Min && value <= Max;

    /// <summary>Limits of the point, otherwise of its quantity.</summary>
    public static ValueRange Of(DataPointDescription point, PipelineDescription description)
    {
        var usual = Of(point.Quantity, description);
        // A single own limit beyond the usual ones leaves the other side open.
        var min = point.Min ?? (point.Max <= usual.Min ? double.NegativeInfinity : usual.Min);
        var max = point.Max ?? (point.Min >= usual.Max ? double.PositiveInfinity : usual.Max);
        return new ValueRange(min, max);
    }

    /// <summary>Units that archives often use instead of SI, with their conversion.</summary>
    public static IReadOnlyList<(string Name, double Factor, double Offset)> OtherUnits(DataPointQuantity quantity) => quantity switch
    {
        DataPointQuantity.GaugePressure or DataPointQuantity.AbsolutePressure =>
            [("МПа", 1e6, 0), ("бар или кгс/см²", 1e5, 0), ("кПа", 1e3, 0)],
        DataPointQuantity.MassFlowRate => [("т/ч", 1 / 3.6, 0)],
        DataPointQuantity.WorkingVolumeFlowRate or DataPointQuantity.StandardVolumeFlowRate => [("м³/ч", 1 / 3600.0, 0)],
        DataPointQuantity.Temperature => [("°C", 1, KelvinOffset)],
        DataPointQuantity.Density => [("г/см³", 1e3, 0)],
        DataPointQuantity.KinematicViscosity => [("сСт", 1e-6, 0)],
        DataPointQuantity.Frequency or DataPointQuantity.Opening => [("проценты", 0.01, 0)],
        _ => throw new ArgumentOutOfRangeException(nameof(quantity))
    };

    private static ValueRange Of(DataPointQuantity quantity, PipelineDescription description) => quantity switch
    {
        DataPointQuantity.GaugePressure or DataPointQuantity.AbsolutePressure => new(1e3, 15e6),
        DataPointQuantity.MassFlowRate => new(-1e4, 1e4),
        DataPointQuantity.WorkingVolumeFlowRate or DataPointQuantity.StandardVolumeFlowRate => new(-10, 10),
        DataPointQuantity.Temperature => new(description.Oils.Select(oil => oil.PourPoint).DefaultIfEmpty(250).Min(), 400),
        DataPointQuantity.Density => new(700, 1100),
        DataPointQuantity.KinematicViscosity => new(1e-7, 1e-2),
        DataPointQuantity.Frequency => new(0, 2),
        DataPointQuantity.Opening => new(0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(quantity))
    };
}
