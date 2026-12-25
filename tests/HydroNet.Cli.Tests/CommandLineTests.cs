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

    [TestCase]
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

    private void UseFolder(Action<Dictionary<string, string>>? change = null)
    {
        DeleteFolder();
        _created = new ProjectFolder(change);
        (_output, _error) = (new StringWriter(), new StringWriter());
    }

    private int Run(params string[] args) => CommandLine.Run(args, _output, _error, CancellationToken.None);
}
