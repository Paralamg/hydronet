using System.Text.Json.Serialization;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Files;

// Contents of the project files. Every field is nullable, so that the reader can report all missing ones at once.

internal abstract record Document
{
    public const int CurrentVersion = 1;

    [JsonPropertyOrder(-1)]
    public int? Version { get; init; }
}

internal sealed record TopologyDocument : Document
{
    public IReadOnlyList<long>? Nodes { get; init; }
    public IReadOnlyList<ArcLink>? Arcs { get; init; }
}

internal sealed record ArcLink(long? Id, long? From, long? To);

internal sealed record ModelsDocument : Document
{
    public double? AtmosphericPressure { get; init; }
    public IReadOnlyList<NodeEntry>? Nodes { get; init; }
    public IReadOnlyList<ArcEntry>? Arcs { get; init; }
}

internal sealed record NodeEntry
{
    public long? Id { get; init; }
    public NodeType? Type { get; init; }
    public string? Name { get; init; }
}

internal enum ArcType
{
    Pipe,
    Pump,
    Valve,
    CheckValve,
    Resistance
}

/// <summary>Fields of all arc types; the reader rejects those of another type.</summary>
internal sealed record ArcEntry
{
    public long? Id { get; init; }
    public ArcType? Type { get; init; }
    public string? Name { get; init; }
    public double? InnerDiameter { get; init; }
    public double? Roughness { get; init; }
    public long? Profile { get; init; }
    public double? Start { get; init; }
    public double? End { get; init; }
    public double? GridStep { get; init; }
    public double? FrictionMultiplier { get; init; }
    public IReadOnlyList<double>? Head { get; init; }
    public double? ImpellerReduction { get; init; }
    public double? Diameter { get; init; }
    public double? Resistance { get; init; }
    public double? OpenResistance { get; init; }
}

internal sealed record ProfilesDocument : Document
{
    public IReadOnlyList<ProfileEntry>? Profiles { get; init; }
}

internal sealed record ProfileEntry
{
    public long? Id { get; init; }
    public string? Name { get; init; }
    public IReadOnlyList<ElevationPoint>? Points { get; init; }
}

internal sealed record FluidsDocument : Document
{
    public IReadOnlyList<OilEntry>? Oils { get; init; }
}

internal sealed record OilEntry
{
    public long? Id { get; init; }
    public string? Name { get; init; }
    public double? Density { get; init; }
    public double? ReferencePressure { get; init; }
    public double? BulkModulus { get; init; }
    public ViscosityEntry? Viscosity { get; init; }
    public double? HeatCapacity { get; init; }
    public double? PourPoint { get; init; }
}

internal enum ViscosityType
{
    Constant,
    Exponential,
    Table
}

internal sealed record ViscosityEntry
{
    public ViscosityType? Type { get; init; }
    public double? Value { get; init; }
    public double? Temperature { get; init; }
    public double? Coefficient { get; init; }
    public IReadOnlyList<double>? Values { get; init; }
}

internal sealed record DataPointsDocument : Document
{
    public double? DefaultMaxGap { get; init; }
    public IReadOnlyList<DataPointEntry>? DataPoints { get; init; }
}

internal enum QuantityType
{
    GaugePressure = DataPointQuantity.GaugePressure,
    AbsolutePressure = DataPointQuantity.AbsolutePressure,
    MassFlow = DataPointQuantity.MassFlowRate,
    WorkingVolumeFlow = DataPointQuantity.WorkingVolumeFlowRate,
    StandardVolumeFlow = DataPointQuantity.StandardVolumeFlowRate,
    Temperature = DataPointQuantity.Temperature,
    Density = DataPointQuantity.Density,
    KinematicViscosity = DataPointQuantity.KinematicViscosity,
    Frequency = DataPointQuantity.Frequency,
    Opening = DataPointQuantity.Opening
}

internal sealed record DataPointEntry
{
    public long? Id { get; init; }
    public string? Name { get; init; }
    public long? Node { get; init; }
    public long? Arc { get; init; }
    public QuantityType? Quantity { get; init; }
    public double? Error { get; init; }
    public double? RelativeError { get; init; }
    public double? MaxGap { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
}

internal sealed record RegimeDocument : Document
{
    public IReadOnlyList<BoundaryEntry>? Nodes { get; init; }
    public IReadOnlyList<PositionEntry>? Arcs { get; init; }
}

internal sealed record BoundaryEntry
{
    public long? Id { get; init; }
    public double? Pressure { get; init; }
    public double? MassFlow { get; init; }
    public double? WorkingVolumeFlow { get; init; }
    public double? StandardVolumeFlow { get; init; }
    public long? Oil { get; init; }
    public double? Temperature { get; init; }
}

internal sealed record PositionEntry
{
    public long? Id { get; init; }
    public double? Frequency { get; init; }
    public double? Opening { get; init; }
}
