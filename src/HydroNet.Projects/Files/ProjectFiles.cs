namespace HydroNet.Projects.Files;

/// <summary>File names of a project folder.</summary>
internal static class ProjectFiles
{
    public const string Topology = "topology.json", Models = "models.json", Profiles = "profiles.json";
    public const string Fluids = "fluids.json", DataPoints = "data_points.json";

    /// <summary>Optional settings of the archive check, read by HydroNet.Calibration.</summary>
    public const string Archive = "archive.json";

    public const string RegimeFolder = "regimes", Extension = ".json";

    public static IReadOnlyList<string> All { get; } = [Topology, Models, Profiles, Fluids, DataPoints];

    public static string Regime(string name) => $"{RegimeFolder}/{name}{Extension}";
}
