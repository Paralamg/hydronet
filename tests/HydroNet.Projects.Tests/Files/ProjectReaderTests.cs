using System.Text;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;
using NUnit.Framework;
using static HydroNet.Projects.Tests.Files.ProjectFolder;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Files;

public class ProjectReaderTests
{
    private ProjectFolder? _folder;

    [TearDown]
    public void DeleteFolder()
    {
        _folder?.Dispose();
        _folder = null;
    }

    [Test]
    public void LoadsExample()
    {
        var project = PipelineProject.Load(ExamplePath);
        Assert.That(project.Warnings, Is.Empty);
        var description = project.Description;
        Assert.That(description.Nodes, Is.EqualTo(new NodeDescription[]
        {
            new(Inlet, NodeType.Supply, "PS1 in"), new(Discharge, Name: "PS1 out"), new(Middle), new(End, NodeType.Offtake, "PS2 in")
        }));
        Assert.That(description.Pipes[1], Is.EqualTo(
            new PipeDescription(SecondPipe, Middle, End, 1, 1e-4, Route, 40_000, 100_000, Name: "KM40-PS2")));
        Assert.That(((PumpDescription)description.Equipment.Single()).Head, Is.EqualTo(new[] { 250, 0, -51.84 }));
        Assert.That(description.Profiles.Single().Points[3], Is.EqualTo(new ElevationPoint(60_000, 250)));
        Assert.That(description.Oils.Single().Viscosity, Is.EqualTo(new ViscosityData.Table(30e-6, 12e-6, 5e-6)));
        Assert.That(description.DataPoints, Is.EqualTo(new DataPointDescription[]
        {
            new(1, new DataPointLocation.AtNode(Middle), DataPointQuantity.GaugePressure, 15_000, false, "PT-1"),
            new(2, new DataPointLocation.OnArc(FirstPipe), DataPointQuantity.WorkingVolumeFlowRate, 0.005, true, "FT-1")
        }));
        var regime = project.Regimes.Single();
        Assert.That(regime.Name, Is.EqualTo(Winter));
        Assert.That(regime.Boundaries[Inlet], Is.EqualTo(
            new BoundaryCondition(BoundaryQuantity.AbsolutePressure, 701_325, new SupplyDescription(Light, 293.15))));
        Assert.That(regime.Boundaries[End].Value, Is.EqualTo(2500 / 3600.0).Within(1e-6));
        Assert.That(regime.EquipmentPositions[Pump], Is.EqualTo(1));
    }

    [Test]
    public void ExampleHasNoCyrillic()
    {
        foreach (var (name, text) in ReadAll(ExamplePath))
            Assert.That((name + text).Any(symbol => symbol is >= '\u0400' and <= '\u04FF'), Is.False, name);
    }

    [Test]
    public void MissingFieldNamesObjectAndField()
    {
        var issue = SingleError(Replace(ModelsFile, "\"inner_diameter\": 1,", "", first: true));
        Assert.That((issue.File, issue.Object), Is.EqualTo((ModelsFile, "дуга 102 «PS1-KM40»")));
        Assert.That(issue.Message, Does.Contain("inner_diameter"));
    }

    [Test]
    public void CollectsMissingFieldsFromAllFiles()
    {
        var errors = Errors(files =>
        {
            Replace(ModelsFile, "\"roughness\": 0.0001,", "", first: true)(files);
            Replace(FluidsFile, "\"density\": 850,", "")(files);
            Replace(Regime, "\"temperature\": 293.15", "\"temperature\": null")(files);
        });
        Assert.That(errors.Select(error => error.File), Is.EquivalentTo(new[] { ModelsFile, FluidsFile, Regime }));
    }

    [TestCase("\"inner_diameter\": 1,", "\"inner_diameter\": \"1 m\",", "inner_diameter")]
    [TestCase("\"inner_diameter\": 1,", "\"diametr\": 1,", "неизвестное поле")]
    [TestCase("\"roughness\": 0.0001,", "\"roughness\": 0.0001, \"roughness\": 0.1,", "повтор")]
    [TestCase("\"type\": \"pump\"", "\"type\": \"rocket\"", "type")]
    [TestCase("\"id\": 101", "\"id\": 1.5", "id")]
    public void RejectsBadFieldWithLine(string from, string to, string fragment)
    {
        var issue = SingleError(Replace(ModelsFile, from, to, first: true));
        Assert.That(issue.File, Is.EqualTo(ModelsFile));
        Assert.That(issue.Line, Is.GreaterThan(1));
        Assert.That(issue.Message, Does.Contain(fragment).And.Not.Contain("System."));
    }

    [TestCase("{ \"version\": 1, \"nodes\": [1, 2")]
    [TestCase("")]
    [TestCase("null")]
    [TestCase("[]")]
    public void ReportsBrokenJson(string text) =>
        Assert.That(SingleError(files => files[Topology] = text).File, Is.EqualTo(Topology));

    [TestCase(Topology, "\"arcs\": [", "\"arcs\": [ null,")]
    [TestCase(ModelsFile, "\"arcs\": [", "\"arcs\": [ null,")]
    [TestCase(FluidsFile, "\"oils\": [", "\"oils\": [ null,")]
    [TestCase(Regime, "\"nodes\": [", "\"nodes\": [ null,")]
    public void RejectsNullItems(string file, string from, string to) =>
        Assert.That(SingleError(Replace(file, from, to)).File, Is.EqualTo(file));

    [Test]
    public void RejectsOtherVersion() =>
        Assert.That(SingleError(Replace(FluidsFile, "\"version\": 1", "\"version\": 2")).Message, Does.Contain("version"));

    [TestCase(Topology)]
    [TestCase(ModelsFile)]
    [TestCase(Profiles)]
    [TestCase(FluidsFile)]
    public void ReportsMissingFile(string file) =>
        Assert.That(SingleError(files => files.Remove(file)).File, Is.EqualTo(file));

    [Test]
    public void DataPointsFileIsOptional() => Assert.That(Check(files => files.Remove(DataPoints)).Issues, Is.Empty);

    [Test]
    public void ReportsMissingFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Assert.That(PipelineProject.Check(path).Issues.Single().Message, Does.Contain("не найдена"));
        Assert.Throws<ProjectException>(() => PipelineProject.Load(path));
    }

    [Test]
    public void RejectsArcWithoutModel()
    {
        var issue = SingleError(Replace(Topology, "\"arcs\": [", "\"arcs\": [ { \"id\": 7, \"from\": 1, \"to\": 2 },"));
        Assert.That((issue.File, issue.Object), Is.EqualTo((ModelsFile, "дуга 7")));
    }

    [Test]
    public void RejectsModelsWithoutTopology()
    {
        var errors = Errors(files =>
        {
            Replace(ModelsFile, "\"nodes\": [", "\"nodes\": [ { \"id\": 7, \"type\": \"supply\" },")(files);
            Replace(ModelsFile, "\"arcs\": [", "\"arcs\": [ { \"id\": 8, \"type\": \"valve\", \"diameter\": 1 },")(files);
        });
        Assert.That(errors.Select(error => error.Object), Is.EquivalentTo(new[] { "узел 7", "дуга 8" }));
    }

    [Test]
    public void RejectsRepeatedIds()
    {
        var errors = Errors(files =>
        {
            Replace(ModelsFile, "\"nodes\": [", "\"nodes\": [ { \"id\": 1, \"type\": \"supply\" },")(files);
            Replace(Regime, "\"nodes\": [", "\"nodes\": [ { \"id\": 4, \"mass_flow\": 1 },")(files);
        });
        Assert.That(errors.Select(error => error.Message).ToArray(), Has.Length.EqualTo(2).And.All.Contain("повтор"));
    }

    [Test]
    public void RejectsFieldOfOtherModel()
    {
        var issue = SingleError(Replace(ModelsFile, "\"type\": \"pump\",", "\"type\": \"pump\", \"roughness\": 0,"));
        Assert.That(issue.Object, Is.EqualTo("дуга 101 «MNA-1»"));
        Assert.That(issue.Message, Does.Contain("roughness").And.Contain("pump"));
    }

    [Test]
    public void ReadsAllEquipment()
    {
        var project = Check(files =>
        {
            Replace(Topology, "\"arcs\": [", """
                "arcs": [ { "id": 7, "from": 1, "to": 2 }, { "id": 8, "from": 1, "to": 2 }, { "id": 9, "from": 1, "to": 2 },
                """)(files);
            Replace(ModelsFile, "\"arcs\": [", """
                "arcs": [ { "id": 7, "type": "valve", "diameter": 0.5 },
                  { "id": 8, "type": "check_valve", "diameter": 0.5, "resistance": 2 },
                  { "id": 9, "type": "resistance", "diameter": 0.5, "resistance": 3, "name": "filter" },
                """)(files);
            Replace(Regime, "\"arcs\": [", "\"arcs\": [ { \"id\": 7, \"opening\": 0.25 },")(files);
        }).Project!;
        Assert.That(project.Description.Equipment.Where(item => item.Id < 10), Is.EqualTo(new EquipmentDescription[]
        {
            new ValveDescription(7, 1, 2, 0.5), new CheckValveDescription(8, 1, 2, 0.5, 2),
            new ResistanceDescription(9, 1, 2, 0.5, 3, "filter")
        }));
        Assert.That(project.Regimes.Single().EquipmentPositions[7], Is.EqualTo(0.25));
    }

    [TestCase("{ \"type\": \"constant\", \"value\": 1e-5 }")]
    [TestCase("{ \"type\": \"exponential\", \"temperature\": 293.15, \"value\": 1e-5, \"coefficient\": 0.03 }")]
    public void ReadsOtherViscosity(string json)
    {
        var data = Check(files => files[FluidsFile] = Oil(json)).Project!.Description.Oils.Single().Viscosity;
        Assert.That(data, Is.EqualTo(json.Contains("constant")
            ? new ViscosityData.Constant(1e-5)
            : (ViscosityData)new ViscosityData.Exponential(293.15, 1e-5, 0.03)));
    }

    [TestCase("{ \"type\": \"table\", \"values\": [3e-5, 1e-5] }", "values")]
    [TestCase("{ \"type\": \"constant\" }", "value")]
    [TestCase("{ \"type\": \"constant\", \"value\": 1e-5, \"coefficient\": 1 }", "coefficient")]
    public void RejectsBadViscosity(string json, string fragment)
    {
        var issue = SingleError(files => files[FluidsFile] = Oil(json));
        Assert.That((issue.File, issue.Object), Is.EqualTo((FluidsFile, "нефть 1")));
        Assert.That(issue.Message, Does.Contain(fragment));
    }

    [TestCase("[0]")]
    [TestCase("[0, 1, 2]")]
    [TestCase("[0, \"1\"]")]
    [TestCase("null")]
    public void RejectsBadElevationPoint(string point)
    {
        var issue = SingleError(files => files[Profiles] =
            $$"""{ "version": 1, "profiles": [{ "id": 1, "points": [{{point}}, [100000, 0]] }] }""");
        Assert.That(issue.File, Is.EqualTo(Profiles));
    }

    [TestCase("\"mass_flow\": 1, \"standard_volume_flow\": 1")]
    [TestCase("")]
    public void RequiresOneBoundaryQuantity(string fields)
    {
        var issue = SingleError(files => files[Regime] = Boundaries(fields.Length == 0 ? "" : ", " + fields));
        Assert.That((issue.File, issue.Object), Is.EqualTo((Regime, "узел 4 «PS2 in»")));
    }

    [Test]
    public void RejectsPositionOfWrongKind()
    {
        var issue = SingleError(Replace(Regime, "\"frequency\": 1", "\"opening\": 1"));
        Assert.That((issue.File, issue.Object), Is.EqualTo((Regime, "дуга 101 «MNA-1»")));
        Assert.That(issue.Message, Does.Contain("frequency"));
    }

    [Test]
    public void ValidatorErrorsHaveFile()
    {
        Assert.That(SingleError(Replace(Topology, "\"to\": 4", "\"to\": 9")).File, Is.EqualTo(Topology));
        DeleteFolder();
        Assert.That(SingleError(Replace(ModelsFile, "\"inner_diameter\": 1,", "\"inner_diameter\": 0,", first: true)).File, Is.EqualTo(ModelsFile));
        DeleteFolder();
        Assert.That(SingleError(Replace(DataPoints, "\"node\": 3", "\"node\": 9")).File, Is.EqualTo(DataPoints));
        DeleteFolder();
        Assert.That(SingleError(Replace(Regime, "\"oil\": 1", "\"oil\": 9")).File, Is.EqualTo(Regime));
    }

    [Test]
    public void RequiresOneDataPointPlaceAndError()
    {
        Assert.That(SingleError(Replace(DataPoints, "\"node\": 3", "\"node\": 3, \"arc\": 102")).Object, Is.EqualTo("точка данных 1 «PT-1»"));
        DeleteFolder();
        Assert.That(SingleError(Replace(DataPoints, "\"error\": 15000", "\"error\": 1, \"relative_error\": 1")).Object,
            Is.EqualTo("точка данных 1 «PT-1»"));
    }

    [TestCase("additives.json")]
    [TestCase("data-points.json")]
    [TestCase("regimes/summer.jsn")]
    public void WarnsAboutUnusedFile(string file)
    {
        var issue = Check(files => files[file] = "{}").Issues.Single();
        Assert.That((issue.Severity, issue.File), Is.EqualTo((IssueSeverity.Warning, file)));
    }

    [Test]
    public void WarnsAboutProjectWithoutRegimes() =>
        Assert.That(Check(files => files.Remove(Regime)).Issues.Single().Severity, Is.EqualTo(IssueSeverity.Warning));

    [Test]
    public void AcceptsByteOrderMark()
    {
        _folder = new ProjectFolder();
        _folder.Write(Topology, [0xEF, 0xBB, 0xBF, .. File.ReadAllBytes(Path.Combine(_folder.Path, Topology))]);
        Assert.That(PipelineProject.Check(_folder.Path).Issues, Is.Empty);
    }

    [Test]
    public void ReportsOtherEncoding()
    {
        _folder = new ProjectFolder();
        var text = Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(_folder.Path, ModelsFile)).Replace("MNA-1", "#"));
        text[Array.IndexOf(text, (byte)'#')] = 0xCD; // a Windows-1251 letter
        _folder.Write(ModelsFile, text);
        Assert.That(PipelineProject.Check(_folder.Path).Issues.Single().File, Is.EqualTo(ModelsFile));
    }

    [Test]
    public void SaveRestoresExampleExactly()
    {
        _folder = new ProjectFolder();
        var target = Path.Combine(_folder.Path, "saved");
        PipelineProject.Load(ExamplePath).Save(target);
        Assert.That(ReadAll(target), Is.EquivalentTo(ReadAll(ExamplePath)));
    }

    [Test]
    public void SaveKeepsProjectBuiltInCode()
    {
        _folder = new ProjectFolder();
        var target = Path.Combine(_folder.Path, "saved");
        var station = StationDescription();
        var project = new PipelineProject(station with
        {
            AtmosphericPressure = 100_000,
            Pipes = [station.Pipes[0] with { GridStep = 250, FrictionMultiplier = 1.1 }, station.Pipes[1]],
            Equipment = [.. station.Equipment, new ValveDescription(7, 1, 2, 0.5, 0.1, "задвижка"),
                new CheckValveDescription(8, 1, 2, 0.5, 2), new ResistanceDescription(9, 1, 2, 0.5, 3)],
            Oils = [.. station.Oils, new OilDescription(2, 900.1, new ViscosityData.Exponential(293.15, 1e-5, 0.03), 260, 2e5, null, 1900),
                new OilDescription(3, 900, new ViscosityData.Constant(1 / 3e5), 260)]
        }, [WinterRegime().WithPosition(7, 0.5).WithPosition(Pump, 0)]);
        project.Save(target);
        var loaded = PipelineProject.Load(target);
        Assert.That(loaded.Description.AtmosphericPressure, Is.EqualTo(100_000));
        Assert.That(loaded.Description.Nodes, Is.EqualTo(project.Description.Nodes));
        Assert.That(loaded.Description.Pipes, Is.EqualTo(project.Description.Pipes));
        Assert.That(loaded.Description.Oils, Is.EqualTo(project.Description.Oils));
        Assert.That(loaded.Description.DataPoints, Is.EqualTo(project.Description.DataPoints));
        Assert.That(loaded.Description.Equipment.OfType<ValveDescription>(), Is.EqualTo(project.Description.Equipment.OfType<ValveDescription>()));
        Assert.That(loaded.Regimes[0].Boundaries, Is.EquivalentTo(project.Regimes[0].Boundaries));
        Assert.That(loaded.Regimes[0].EquipmentPositions, Is.EquivalentTo(project.Regimes[0].EquipmentPositions));
    }

    [Test]
    public void SaveDoesNotTouchFilledFolder()
    {
        _folder = new ProjectFolder();
        var before = ReadAll(_folder.Path);
        Assert.Throws<IOException>(() => Station().Save(_folder.Path));
        Assert.That(ReadAll(_folder.Path), Is.EquivalentTo(before));
    }

    [TestCase("a/b")]
    [TestCase("..")]
    [TestCase("a:b")]
    public void SaveRejectsRegimeNameUnfitForFile(string name)
    {
        _folder = new ProjectFolder();
        var target = Path.Combine(_folder.Path, "saved");
        var project = new PipelineProject(StationDescription(), [WinterRegime() with { Name = name }]);
        Assert.Throws<ArgumentException>(() => project.Save(target));
        Assert.That(Directory.Exists(target), Is.False);
    }

    [TestCase("\"type\": \"pump\",", "\"type\": \"pump\", \"diameter\": 1e999,")]
    [TestCase("\"inner_diameter\": 1,", "\"inner_diameter\": 1e999,")]
    [TestCase("-51.84", "-1e999")]
    public void RejectsNumberOutOfRange(string from, string to)
    {
        var issue = SingleError(Replace(ModelsFile, from, to, first: true));
        Assert.That((issue.File, issue.Line is > 1), Is.EqualTo((ModelsFile, true)));
        Assert.That(issue.Message, Does.Contain("недопустимое значение"));
    }

    [Test]
    public void RejectsProfileNumberOutOfRange() =>
        Assert.That(SingleError(Replace(Profiles, "[100000, 100]", "[1e999, 100]")).File, Is.EqualTo(Profiles));

    [TestCase(Topology, "\"arcs\"", "arcs")]
    [TestCase(Topology, "\"nodes\"", "nodes")]
    [TestCase(ModelsFile, "\"arcs\"", "arcs")]
    public void MissingListIsReportedOnce(string file, string key, string field)
    {
        // Renaming the list would be an unknown field, so give an explicit null and drop the content.
        var issue = SingleError(files =>
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(files[file])!;
            root[key.Trim('"')] = null;
            files[file] = root.ToJsonString();
        });
        Assert.That((issue.File, issue.Message), Is.EqualTo((file, $"не задано поле {field}")));
    }

    [Test]
    public void ArcWithoutIdIsReportedOnce() =>
        Assert.That(SingleError(Replace(Topology, "\"id\": 101,", "")).File, Is.EqualTo(Topology));

    [TestCase("{ \"version\": 2, \"streams\": [] }")]
    [TestCase("{ \"streams\": [{ \"version\": 1 }], \"version\": 2 }")]
    public void NewerVersionIsNamedBeforeItsNewFields(string text)
    {
        var issue = SingleError(files => files[Topology] = text);
        Assert.That((issue.File, issue.Message), Is.EqualTo((Topology, "version 2 не поддерживается, требуется 1")));
    }

    [Test]
    public void HonoursCancellation()
    {
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => PipelineProject.Check(ExamplePath, token));
        Assert.Throws<OperationCanceledException>(() => PipelineProject.Load(ExamplePath, token));
    }

    [Test]
    public void FailedSaveLeavesNothing()
    {
        _folder = new ProjectFolder();
        var target = Path.Combine(_folder.Path, "saved");
        var project = new PipelineProject(StationDescription(),
            [WinterRegime(), WinterRegime() with { Name = new string('x', 300) }]);
        Assert.That(() => project.Save(target), Throws.InstanceOf<IOException>());
        Assert.That(Directory.Exists(target), Is.False);
        Directory.CreateDirectory(target);
        Assert.That(() => project.Save(target), Throws.InstanceOf<IOException>());
        Assert.That(Directory.EnumerateFileSystemEntries(target), Is.Empty);
    }

    [Test]
    public void ReadsDataPointLimits()
    {
        var description = Check(files =>
        {
            Replace(DataPoints, "\"version\": 1,", "\"version\": 1, \"default_max_gap\": 300,")(files);
            Replace(DataPoints, "\"error\": 15000", "\"error\": 15000, \"max_gap\": 86400, \"min\": 0, \"max\": 7e6")(files);
        }).Project!.Description;
        Assert.That(description.DefaultMaxGap, Is.EqualTo(300));
        Assert.That((description.DataPoints[0].MaxGap, description.DataPoints[0].Min, description.DataPoints[0].Max),
            Is.EqualTo((86400.0, 0.0, 7e6)));
        Assert.That((description.DataPoints[1].MaxGap, description.DataPoints[1].Min, description.DataPoints[1].Max),
            Is.EqualTo(((double?)null, (double?)null, (double?)null)));
    }

    [Test]
    public void ReadsEquipmentPositions()
    {
        var point = Check(AddPoint("\"id\": 3, \"arc\": 101, \"quantity\": \"frequency\"")).Project!.Description.DataPoints[0];
        Assert.That(point, Is.EqualTo(
            new DataPointDescription(3, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false)));
    }

    [TestCase("error")]
    [TestCase("relative_error")]
    public void RejectsErrorOfPosition(string field)
    {
        var issue = SingleError(AddPoint($"\"id\": 3, \"arc\": 101, \"quantity\": \"frequency\", \"{field}\": 0.1"));
        Assert.That((issue.File, issue.Object), Is.EqualTo((DataPoints, "точка данных 3")));
        Assert.That(issue.Message, Does.Contain("error"));
    }

    [Test]
    public void SaveKeepsDataPointLimits()
    {
        _folder = new ProjectFolder();
        var target = Path.Combine(_folder.Path, "saved");
        var station = StationDescription();
        var project = new PipelineProject(station with
        {
            DefaultMaxGap = 300,
            DataPoints = [station.DataPoints[0] with { MaxGap = 86400, Min = 0, Max = 7e6 },
                new DataPointDescription(2, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false)]
        }, [WinterRegime()]);
        project.Save(target);
        var loaded = PipelineProject.Load(target).Description;
        Assert.That(loaded.DefaultMaxGap, Is.EqualTo(300));
        Assert.That(loaded.DataPoints, Is.EqualTo(project.Description.DataPoints));
    }

    private static Action<Dictionary<string, string>> AddPoint(string fields) =>
        Replace(DataPoints, "\"data_points\": [", $"\"data_points\": [ {{ {fields} }},");

    private static string Oil(string viscosity) =>
        $$"""{ "version": 1, "oils": [{ "id": 1, "density": 850, "viscosity": {{viscosity}}, "pour_point": 263.15 }] }""";

    private static string Boundaries(string end) =>
        $$"""{ "version": 1, "nodes": [{ "id": 1, "pressure": 701325, "oil": 1, "temperature": 293.15 }, { "id": 4{{end}} }] }""";

    private static Action<Dictionary<string, string>> Replace(string file, string from, string to, bool first = false) => files =>
    {
        var text = files[file];
        var index = text.IndexOf(from, StringComparison.Ordinal);
        Assert.That(index, Is.Not.Negative, $"{from} is absent in {file}");
        files[file] = first ? text[..index] + to + text[(index + from.Length)..] : text.Replace(from, to);
    };

    private ProjectCheckResult Check(Action<Dictionary<string, string>> change)
    {
        _folder = new ProjectFolder(change);
        return PipelineProject.Check(_folder.Path);
    }

    private ProjectIssue[] Errors(Action<Dictionary<string, string>> change)
    {
        var result = Check(change);
        Assert.That(result.Project, Is.Null);
        return [.. result.Issues.Where(issue => issue.Severity == IssueSeverity.Error)];
    }

    private ProjectIssue SingleError(Action<Dictionary<string, string>> change)
    {
        var errors = Errors(change);
        Assert.That(errors, Has.Length.EqualTo(1), string.Join("; ", errors.Select(error => error.ToString())));
        return errors[0];
    }
}
