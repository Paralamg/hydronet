namespace HydroNet.Projects.Validation;

internal enum SourceKind
{
    Scheme,
    Node,
    Arc,
    Oil,
    Sensor,
    Regime,
    Boundary,
    Position
}

/// <summary>Place in the description. The file reader keeps lines by it: a node name alone occurs in several files.</summary>
internal readonly record struct IssueSource(SourceKind Kind, string Name = "", string Regime = "");

/// <summary>Objects dropped by the file reader. References to them are not reported once more.</summary>
internal sealed class ReadGaps
{
    /// <summary>The whole list could not be read, so any reference to it may be valid.</summary>
    public bool Nodes { get; set; }

    /// <inheritdoc cref="Nodes"/>
    public bool Arcs { get; set; }

    /// <inheritdoc cref="Nodes"/>
    public bool Oils { get; set; }

    public HashSet<string> BrokenArcs { get; } = [];

    public HashSet<string> BrokenOils { get; } = [];

    /// <summary>Regimes with dropped boundaries: a missing supply or pressure may be one of those.</summary>
    public HashSet<string> IncompleteRegimes { get; } = [];

    public bool HidesArc(string name) => Arcs || BrokenArcs.Contains(name);

    public bool HidesOil(string name) => Oils || BrokenOils.Contains(name);
}
