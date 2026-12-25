using System.Text;

namespace HydroNet.Projects.Tests.Files;

/// <summary>Temporary copy of the example project with some files changed.</summary>
internal sealed class ProjectFolder : IDisposable
{
    public const string Scheme = "схема.yaml", Oils = "нефти.yaml", Sensors = "датчики.yaml";
    public const string Regime = "режимы/зимний.yaml", Profile = "профиль/НПС-1 – НПС-2.csv";

    public static string ExamplePath { get; } = FindExample();

    public ProjectFolder(Action<Dictionary<string, string>>? change = null)
    {
        var files = Directory.EnumerateFiles(ExamplePath, "*", SearchOption.AllDirectories)
            .Select(path => (Name: System.IO.Path.GetRelativePath(ExamplePath, path).Replace('\\', '/').Normalize(), path))
            .Where(file => !file.Name.StartsWith("отчёты/"))
            .ToDictionary(file => file.Name, file => File.ReadAllText(file.path));
        change?.Invoke(files);
        foreach (var (name, text) in files)
            Write(name, Encoding.UTF8.GetBytes(text));
    }

    public string Path { get; } = Directory.CreateTempSubdirectory("hydronet-").FullName;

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
                return System.IO.Path.Combine(folder.FullName, "examples", "uchastok");
        throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
