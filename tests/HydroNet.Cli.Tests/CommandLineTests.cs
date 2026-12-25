using System.Text;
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

    private string Reports => Path.Combine(Folder.Path, "отчёты");

    [Test]
    public void CheckAcceptsExample()
    {
        Assert.That(Run("check", Folder.Path), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("трубы: 1").And.Contain("датчики: 2").And.Contain("режимы: 1"));
        Assert.That(_error.ToString(), Is.Empty);
    }

    [Test]
    public void CheckPrintsFileLineObject()
    {
        UseFolder(files => files["схема.yaml"] = files["схема.yaml"].Replace("1000 мм", "1000"));
        Assert.That(Run("check", Folder.Path), Is.EqualTo(1));
        Assert.That(_output.ToString().Split(Environment.NewLine),
            Has.Some.StartsWith("схема.yaml:8: НПС-1 – НПС-2: "));
        Assert.That(File.Exists(Path.Combine(Reports, "check.md")), Is.True);
    }

    [Test]
    public void CheckWarningsKeepSuccess()
    {
        UseFolder(files => files["присадки.yaml"] = "М: {}");
        Assert.That(Run("check", Folder.Path), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("присадка в расчёте не учтена"));
    }

    [Test]
    public void CheckWritesReports()
    {
        UseFolder(files => files["схема.yaml"] = files["схема.yaml"].Replace("1000 мм", "1000"));
        var target = Path.Combine(Folder.Path, "другая", "папка");
        Assert.That(Run("check", Folder.Path, "--отчёт", target), Is.EqualTo(1));
        Assert.That(File.ReadAllText(Path.Combine(target, "check.md")), Does.Contain("НПС-1 – НПС-2"));
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(target, "check.json"))).RootElement;
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("isValid").GetBoolean(), Is.False);
        var issue = root.GetProperty("issues")[0];
        Assert.That(issue.GetProperty("severity").GetString(), Is.EqualTo("error"));
        Assert.That(issue.GetProperty("line").GetInt32(), Is.EqualTo(8));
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
        Assert.That(Run("steady", Folder.Path, "--режим", "зимний"), Is.Zero, _error.ToString());
        Assert.That(_output.ToString(), Does.Contain("# Стационарный режим «зимний»").And.Contain("PT-1"));
        Assert.That(_output.ToString(), Does.Contain(File.ReadAllText(Path.Combine(Reports, "steady-зимний.md"))));
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Reports, "steady-зимний.json")));
        Assert.That(json.RootElement.GetProperty("regime").GetString(), Is.EqualTo("зимний"));
    }

    [Test]
    public void AcceptsDecomposedUnicodeAndPlainE()
    {
        var target = Path.Combine(Folder.Path, "итог");
        Assert.That(Run("steady", Folder.Path, "--режим".Normalize(NormalizationForm.FormD),
            "зимний".Normalize(NormalizationForm.FormD), "--отчет", target), Is.Zero, _error.ToString());
        Assert.That(File.Exists(Path.Combine(target, "steady-зимний.md")), Is.True);
    }

    [Test]
    public void SteadyUnknownRegime()
    {
        Assert.That(Run("steady", Folder.Path, "--режим", "летний"), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("летний").And.Contain("зимний"));
    }

    [Test]
    public void SteadyPrintsProjectErrors()
    {
        UseFolder(files => files["схема.yaml"] = files["схема.yaml"].Replace("1000 мм", "1000"));
        Assert.That(Run("steady", Folder.Path, "--режим", "зимний"), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("схема.yaml:8: НПС-1 – НПС-2: "));
    }

    [Test]
    public void SteadyFailureReturnsTwo()
    {
        UseFolder(files => files["режимы/зимний.yaml"] =
            files["режимы/зимний.yaml"].Replace("{ частота: 100 % }", "остановлен"));
        Assert.That(Run("steady", Folder.Path, "--режим", "зимний"), Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("НПС-2/вход").And.Not.Contain("   at "));
        Assert.That(Directory.Exists(Reports), Is.False);
    }

    [Test]
    public void SteadyCancelledReturnsTwo()
    {
        Assert.That(CommandLine.Run(["steady", Folder.Path, "--режим", "зимний"], _output, _error,
            new CancellationToken(true)), Is.EqualTo(2));
        Assert.That(_error.ToString(), Does.Contain("прерван"));
    }

    [TestCase]
    [TestCase("calibrate", "папка")]
    [TestCase("check")]
    [TestCase("check", "")]
    [TestCase("check", "папка", "лишнее")]
    [TestCase("check", "папка", "--режим", "зимний")]
    [TestCase("check", "папка", "--отчёт")]
    [TestCase("steady", "папка")]
    [TestCase("steady", "папка", "--режим")]
    [TestCase("steady", "папка", "--режим", "--отчёт")]
    [TestCase("steady", "папка", "--режим", "а", "--режим", "б")]
    [TestCase("steady", "папка", "--неизвестный", "а")]
    public void UnknownCommandOrMissingKey(params string[] args)
    {
        Assert.That(Run(args), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("hydronet steady <папка> --режим <имя>"));
        Assert.That(_output.ToString(), Is.Empty);
    }

    [Test]
    public void HelpSucceeds()
    {
        Assert.That(Run("--help"), Is.Zero);
        Assert.That(_output.ToString(), Does.Contain("hydronet check <папка>"));
    }

    [TestCase("check")]
    [TestCase("steady", "--режим", "зимний")]
    public void ReportFolderNotWritable(string command, params string[] keys)
    {
        var occupied = Path.Combine(Folder.Path, "схема.yaml");
        Assert.That(Run([command, Folder.Path, .. keys, "--отчёт", occupied]), Is.EqualTo(1));
        Assert.That(_error.ToString(), Does.Contain("отчёт").And.Not.Contain("   at "));
    }

    private void UseFolder(Action<Dictionary<string, string>>? change = null)
    {
        DeleteFolder();
        _created = new ProjectFolder(change);
        (_output, _error) = (new StringWriter(), new StringWriter());
    }

    private int Run(params string[] args) => CommandLine.Run(args, _output, _error, CancellationToken.None);
}
