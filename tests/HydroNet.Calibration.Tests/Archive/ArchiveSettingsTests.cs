using HydroNet.Calibration.Archive;
using HydroNet.Projects;
using HydroNet.Projects.Tests.Files;
using HydroNet.Projects.Validation;
using NUnit.Framework;

namespace HydroNet.Calibration.Tests.Archive;

public class ArchiveSettingsTests
{
    private const string Full = """
        {
          "version": 1,
          "quality": { "good": ["192"], "uncertain": ["64"], "bad": ["0"] },
          "overrides": [
            { "data_point": 1, "from": "2026-08-03T17:10:00+03:00", "to": "2026-08-19T08:00:00Z",
              "status": "excluded", "comment": "замена датчика" }
          ]
        }
        """;

    [Test]
    public void LoadsFile()
    {
        var settings = Load(Full);
        Assert.That(settings.Quality!.Good, Is.EquivalentTo(new[] { "192" }));
        Assert.That(settings.Quality.Uncertain, Is.EquivalentTo(new[] { "64" }));
        Assert.That(settings.Quality.Bad, Is.EquivalentTo(new[] { "0" }));
        Assert.That(settings.Overrides, Is.EqualTo(new[]
        {
            new StatusOverride(1, new DateTime(2026, 8, 3, 14, 10, 0, DateTimeKind.Utc), new DateTime(2026, 8, 19, 8, 0, 0, DateTimeKind.Utc),
                DataStatus.Excluded, "замена датчика")
        }));
        Assert.That(settings.Thresholds, Is.EqualTo(new CheckThresholds()));
    }

    [Test]
    public void MissingFileGivesDefault() => Assert.That(Load(null), Is.SameAs(ArchiveSettings.Default));

    [Test]
    public void SectionsAreOptional()
    {
        var settings = Load("""{ "version": 1 }""");
        Assert.That(settings.Quality, Is.Null);
        Assert.That(settings.Overrides, Is.Empty);
    }

    [Test]
    public void ProjectCheckKnowsFile()
    {
        using var folder = new ProjectFolder(files => files["archive.json"] = Full);
        Assert.That(PipelineProject.Check(folder.Path).Issues, Is.Empty);
    }

    [TestCase("\"bad\": [\"0\"]", "\"bad\": [\"192\"]", "192")]
    [TestCase("\"bad\"", "\"worst\"", "worst")]
    [TestCase("08:00:00Z", "08:00:00", "to")]
    [TestCase("2026-08-19", "2026-08-01", "from")]
    [TestCase("\"data_point\": 1,", "", "data_point")]
    [TestCase("\"status\": \"excluded\",", "", "status")]
    [TestCase("\"version\": 1", "\"version\": 2", "version")]
    public void RejectsInvalidFile(string from, string to, string fragment)
    {
        var issue = Error(Full.Replace(from, to));
        Assert.That(issue.File, Is.EqualTo("archive.json"));
        Assert.That(issue.Message, Does.Contain(fragment));
    }

    [Test]
    public void RejectsOverlappingOverridesOfOnePoint()
    {
        Assert.That(Error(Overrides((1, 0, 2), (1, 1, 3))).Message, Does.Contain("пересека"));
        Assert.That(Load(Overrides((1, 0, 2), (1, 2, 3))).Overrides, Has.Count.EqualTo(2));
        Assert.That(Load(Overrides((1, 0, 2), (2, 1, 3))).Overrides, Has.Count.EqualTo(2));
    }

    private static string Overrides(params (long Point, int From, int To)[] items) =>
        $$"""{ "version": 1, "overrides": [{{string.Join(",", items.Select(item =>
            $$"""{ "data_point": {{item.Point}}, "from": "2026-08-01T0{{item.From}}:00:00Z", "to": "2026-08-01T0{{item.To}}:00:00Z", "status": "good" }"""))}}] }""";

    private static ProjectIssue Error(string text) => Assert.Throws<ProjectException>(() => Load(text))!.Issues.Single();

    private static ArchiveSettings Load(string? text)
    {
        using var folder = new ProjectFolder(files =>
        {
            if (text is not null)
                files["archive.json"] = text;
        });
        return ArchiveSettings.Load(folder.Path);
    }
}
