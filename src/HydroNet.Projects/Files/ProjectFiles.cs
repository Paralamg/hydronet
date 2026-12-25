using System.Text;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Files;

/// <summary>Finds and reads files of a project folder. Names are compared in Unicode form C: macOS may keep them in form D.</summary>
internal sealed class ProjectFiles(string directory, List<ProjectIssue> issues)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public bool Exists(string file) => Find(file) is not null;

    /// <summary>Paths like <c>режимы/зимний.yaml</c> in form C, ordered by name.</summary>
    public IReadOnlyList<string> List(string folder, string extension) =>
        FindFolder(folder) is not { } path
            ? []
            : [.. Directory.EnumerateFiles(path)
                .Select(file => Normalize(Path.GetFileName(file)))
                .Where(name => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !name.StartsWith('.'))
                .Order(StringComparer.Ordinal)
                .Select(name => $"{folder}/{name}")];

    /// <summary>Text without BOM, or null after a reported error.</summary>
    public string? Read(string file, string? name = null)
    {
        try
        {
            if (Find(file) is not { } path)
            {
                Report("файл не найден");
                return null;
            }

            var text = Utf8.GetString(File.ReadAllBytes(path));
            return text.StartsWith('\uFEFF') ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            Report("файл не в кодировке UTF-8; сохраните его заново в UTF-8 (в Excel — «CSV UTF-8»)");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report($"файл не читается: {error.Message}");
        }

        return null;

        void Report(string message) => issues.Add(new ProjectIssue(IssueSeverity.Error, message, name, file));
    }

    private string? Find(string file)
    {
        var separator = file.IndexOf('/');
        var folder = separator < 0 ? directory : FindFolder(file[..separator]);
        return folder is null ? null : Match(Directory.EnumerateFiles(folder), file[(separator + 1)..]);
    }

    private string? FindFolder(string folder) => Match(Directory.EnumerateDirectories(directory), folder);

    private static string? Match(IEnumerable<string> paths, string name)
    {
        var expected = Normalize(name);
        return paths.FirstOrDefault(path => Normalize(Path.GetFileName(path)) == expected);
    }

    private static string Normalize(string name) => name.Normalize(NormalizationForm.FormC);
}
