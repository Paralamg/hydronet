using System.Text;

namespace HydroNet.Projects.Tests.Files;

/// <summary>Temporary copy of the example project with some files changed.</summary>
internal sealed class ProjectFolder : IDisposable
{
    public const string Topology = "topology.json", ModelsFile = "models.json", Profiles = "profiles.json";
    public const string FluidsFile = "fluids.json", DataPoints = "data_points.json", Regime = "regimes/winter.json";

    public static string ExamplePath { get; } = FindExample();

    public ProjectFolder(Action<Dictionary<string, string>>? change = null)
    {
        var files = ReadAll(ExamplePath);
        change?.Invoke(files);
        foreach (var (name, text) in files)
            Write(name, Encoding.UTF8.GetBytes(text));
    }

    public string Path { get; } = Directory.CreateTempSubdirectory("hydronet-").FullName;

    public static Dictionary<string, string> ReadAll(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => (Name: System.IO.Path.GetRelativePath(folder, path).Replace('\\', '/'), path))
            .Where(file => !file.Name.StartsWith("reports/"))
            .ToDictionary(file => file.Name, file => File.ReadAllText(file.path));

    public void Write(string name, byte[] content)
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public void Dispose() => Directory.Delete(Path, true);

    private static string FindExample()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(System.IO.Path.Combine(folder.FullName, "HydroNet.slnx")))
                return System.IO.Path.Combine(folder.FullName, "examples", "section");
        throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
