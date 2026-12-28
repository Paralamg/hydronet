using System.Text.Json;
using HydroNet.Projects.Tests.Files;
using NUnit.Framework;

namespace HydroNet.Cli.Tests;

public class CommandLineTests
{
    private ProjectFolder? _created;
    private StringWriter _output = null!, _error = null!;

    [SetUp]
    public void CreateFolder() => UseFolder();

    [TearDown]
    public void DeleteFolder()
    {
        _created?.Dispose();
        _created = null;
    }

    private ProjectFolder Folder => _created!;

    private string Reports => Path.Combine(Folder.Path, "reports");

    [Test]
    public void CheckAcceptsExample()
    {
        Assert.That(Run("check", Folder.Path), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("трубы: 2").And.Contain("точки данных: 2").And.Contain("режимы: 1"));
        Assert.That(_error.ToString(), Is.Empty);
    }

    [Test]
    public void CheckPrintsFileLineAndReason()
    {
        UseFolder(files => files["models.json"] = files["models.json"].Replace("\"head\"", "\"heads\""));
        Assert.That(Run("check", Folder.Path), Is.EqualTo(1));
        Assert.That(_output.ToString().Split(Environment.NewLine),
            Has.Some.Match(@"^models\.json:\d+: .*arcs\[0\]\.heads"));
        Assert.That(File.Exists(Path.Combine(Reports, "check.md")), Is.True);
    }

    [Test]
    public void CheckWarningsKeepSuccess()
    {
        UseFolder(files => files["additives.json"] = "{}");
        Assert.That(Run("check", Folder.Path), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("additives.json"));
    }

    [Test]
    public void CheckWritesReports()
    {
        UseFolder(files => files["models.json"] = files["models.json"].Replace("\"head\"", "\"heads\""));
        var target = Path.Combine(Folder.Path, "other", "folder");
        Assert.That(Run("check", Folder.Path, "--report", target), Is.EqualTo(1));
        Assert.That(File.ReadAllText(Path.Combine(target, "check.md")), Does.Contain("arcs[0].heads"));
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(target, "check.json"))).RootElement;
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("is_valid").GetBoolean(), Is.False);
        var issue = root.GetProperty("issues")[0];
        Assert.That(issue.GetProperty("severity").GetString(), Is.EqualTo("error"));
        Assert.That(issue.GetProperty("line").GetInt32(), Is.GreaterThan(1));
        Assert.That(Directory.Exists(Reports), Is.False);
    }

    [Test]
    public void CheckOfMissingFolderDoesNotCreateIt()
    {
        var missing = Path.Combine(Folder.Path, "нет такой");
        Assert.That(Run("check", missing), Is.EqualTo(1));
        Assert.That(_output.ToString() + _error, Does.Contain("не найдена"));
        Assert.That(Directory.Exists(missing), Is.False);
    }

    [Test]
    public void SteadyPrintsAndWritesReports()
    {
        Assert.That(Run("steady", Folder.Path, "--regime", "winter"), Is.Zero, _error.ToString());
        Assert.That(_output.ToString(), Does.Contain("# Стационарный режим «winter»").And.Contain("PT-1"));
        Assert.That(_output.ToString(), Does.Contain(File.ReadAllText(Path.Combine(Reports, "steady-winter.md"))));
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Reports, "steady-winter.json")));
        Assert.That(json.RootElement.GetProperty("regime").GetString(), Is.EqualTo("winter"));
    }

    [Test]
    public void SteadyUnknownRegime()
    {
        Assert.That(Run("steady", Folder.Path, "--regime", "summer"), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("summer").And.Contain("winter"));
    }

    [Test]
    public void SteadyPrintsProjectErrors()
    {
        UseFolder(files => files["models.json"] = files["models.json"].Replace("\"head\"", "\"heads\""));
        Assert.That(Run("steady", Folder.Path, "--regime", "winter"), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("models.json:"));
    }

    [Test]
    public void SteadyFailureReturnsTwo()
    {
        UseFolder(files => files["regimes/winter.json"] =
            files["regimes/winter.json"].Replace("\"frequency\": 1", "\"frequency\": 0"));
        Assert.That(Run("steady", Folder.Path, "--regime", "winter"), Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("PS2 in").And.Not.Contain("   at "));
        Assert.That(Directory.Exists(Reports), Is.False);
    }

    [Test]
    public void SteadyCancelledReturnsTwo()
    {
        Assert.That(CommandLine.Run(["steady", Folder.Path, "--regime", "winter"], _output, _error,
            new CancellationToken(true)), Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("прерван"));
    }

    [Test]
    public void CheckCancelledReturnsTwo()
    {
        Assert.That(CommandLine.Run(["check", Folder.Path], _output, _error, new CancellationToken(true)), Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("прерван"));
        Assert.That(Directory.Exists(Reports), Is.False);
    }

    [Test]
    public void ArchiveChecksExample()
    {
        Assert.That(Run("archive", Folder.Path, "--data", ExampleArchive), Is.Zero, _error.ToString());
        Assert.That(_output.ToString(), Does.Contain(File.ReadAllText(Path.Combine(Reports, "archive-report.md"))));
        var points = JsonDocument.Parse(File.ReadAllText(Path.Combine(Reports, "archive-report.json"))).RootElement.GetProperty("points");
        var finding = points[0].GetProperty("findings").EnumerateArray().Single();
        Assert.That(finding.GetProperty("reason").GetString(), Is.EqualTo("gap"));
        Assert.That(finding.GetProperty("from").GetString(), Is.EqualTo("2026-08-01T00:49:00Z"));
        Assert.That(finding.GetProperty("to").GetString(), Is.EqualTo("2026-08-01T01:05:00Z"));
        var bad = points[0].GetProperty("bad_samples").EnumerateArray().Single();
        Assert.That((bad.GetProperty("reason").GetString(), bad.GetProperty("count").GetInt32()), Is.EqualTo(("out_of_range", 1)));
        Assert.That(points[1].GetProperty("findings").GetArrayLength(), Is.Zero);
    }

    [Test]
    public void ArchiveUsesPeriodAndSettings()
    {
        UseFolder(files => files["archive.json"] = """
            { "version": 1, "overrides": [{ "data_point": 1, "from": "2026-08-01T00:00:00Z", "to": "2026-08-02T00:00:00Z",
              "status": "excluded", "comment": "ремонт" }] }
            """);
        Assert.That(Run("archive", Folder.Path, "--data", ExampleArchive, "--from", "2026-08-01T03:00:00+03:00",
            "--to", "2026-08-01T00:30:00Z"), Is.Zero, _error.ToString());
        Assert.That(_output.ToString(), Does.Contain("2026-08-01 00:00:00 – 2026-08-01 00:30:00").And.Contain("«ремонт»"));
    }

    [Test]
    public void ArchiveReturnsSuccessForBadSensors()
    {
        var data = Write("time;data_point;value\n2026-08-01T00:00:00Z;1;0\n2026-08-01T02:00:00Z;1;0\n");
        Assert.That(Run("archive", Folder.Path, "--data", data), Is.Zero, _error.ToString());
    }

    [Test]
    public void ArchiveReportsBadRow()
    {
        var data = Write("time;data_point;value\n2026-08-01T00:00:00Z;1;0\n2026-08-01T00:01:00Z;1\n");
        Assert.That(Run("archive", Folder.Path, "--data", data), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("data.csv:3").And.Not.Contain("   at "));
        Assert.That(Directory.Exists(Reports), Is.False);
    }

    [TestCase("2026-08-01T00:00:00", "2026-08-01T01:00:00Z", "--from")]
    [TestCase("2026-08-01T01:00:00Z", "2026-08-01T00:00:00Z", "раньше конца")]
    [TestCase("2027-08-01T00:00:00Z", "2027-08-02T00:00:00Z", "ни одного измерения")]
    public void ArchiveRejectsBadPeriod(string from, string to, string reason)
    {
        Assert.That(Run("archive", Folder.Path, "--data", ExampleArchive, "--from", from, "--to", to), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain(reason).And.Not.Contain("(Parameter"));
    }

    [Test]
    public void ArchiveReportsBadProjectAndSettings()
    {
        UseFolder(files => files["archive.json"] = "{ \"version\": 1, \"overrides\": [{}] }");
        Assert.That(Run("archive", Folder.Path, "--data", ExampleArchive), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("archive.json"));
    }

    [Test]
    public void ArchiveReportInProjectFolderKeepsSettings()
    {
        const string settings = "{ \"version\": 1 }";
        UseFolder(files => files["archive.json"] = settings);
        Assert.That(Run("archive", Folder.Path, "--data", ExampleArchive, "--report", Folder.Path), Is.Zero);
        Assert.That(File.ReadAllText(Path.Combine(Folder.Path, "archive.json")), Is.EqualTo(settings));
    }

    [Test]
    public void ArchiveCancelledReturnsTwo()
    {
        Assert.That(CommandLine.Run(["archive", Folder.Path, "--data", ExampleArchive], _output, _error, new CancellationToken(true)),
            Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("прерван"));
    }

    [TestCase]
    [TestCase("archive", "папка")]
    [TestCase("archive", "папка", "--data")]
    [TestCase("archive", "папка", "--data", "а", "--regime", "winter")]
    [TestCase("archive", "папка", "--data", "а", "--data", "б")]
    [TestCase("check", "папка", "--data", "а")]
    [TestCase("steady", "папка", "--regime", "а", "--from", "2026-08-01T00:00:00Z")]
    [TestCase("calibrate", "папка")]
    [TestCase("check")]
    [TestCase("check", "")]
    [TestCase("check", "папка", "лишнее")]
    [TestCase("check", "папка", "--regime", "winter")]
    [TestCase("check", "папка", "--report")]
    [TestCase("steady", "папка")]
    [TestCase("steady", "папка", "--regime")]
    [TestCase("steady", "папка", "--regime", "--report")]
    [TestCase("steady", "папка", "--regime", "а", "--regime", "б")]
    [TestCase("steady", "папка", "--unknown", "а")]
    public void UnknownCommandOrMissingKey(params string[] args)
    {
        Assert.That(Run(args), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("hydronet steady <папка> --regime <имя>"));
        Assert.That(_output.ToString(), Is.Empty);
    }

    [Test]
    public void HelpSucceeds()
    {
        Assert.That(Run("--help"), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("hydronet check <папка>"));
    }

    [TestCase("check")]
    [TestCase("steady", "--regime", "winter")]
    public void ReportFolderNotWritable(string command, params string[] keys)
    {
        var occupied = Path.Combine(Folder.Path, "topology.json");
        Assert.That(Run([command, Folder.Path, .. keys, "--report", occupied]), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("отчёты").And.Not.Contain("   at "));
    }

    private static string ExampleArchive => Path.Combine(ProjectFolder.ExamplePath, "..", "section-archive.csv");

    private string Write(string text)
    {
        var path = Path.Combine(Folder.Path, "data.csv");
        File.WriteAllText(path, text);
        return path;
    }

    private void UseFolder(Action<Dictionary<string, string>>? change = null)
    {
        DeleteFolder();
        _created = new ProjectFolder(change);
        (_output, _error) = (new StringWriter(), new StringWriter());
    }

    private int Run(params string[] args) => CommandLine.Run(args, _output, _error, CancellationToken.None);
}
