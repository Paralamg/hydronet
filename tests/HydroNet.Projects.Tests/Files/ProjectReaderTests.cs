using System.Text;
using HydroNet.Fluids.Oil;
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
        var pipe = project.Description.Pipes.Single();
        Assert.That(pipe.InnerDiameter, Is.EqualTo(1.0).Within(1e-12));
        Assert.That(pipe.Roughness, Is.EqualTo(1e-4).Within(1e-12));
        Assert.That(pipe.Profile[^1].Coordinate - pipe.Profile[0].Coordinate, Is.EqualTo(100_000).Within(1e-6));
        var pump = (PumpDescription)project.Description.Equipment.Single();
        Assert.That(pump.Head, Is.EqualTo(new[] { 250, 0, -4e-6 }));
        var oil = project.Description.Oils.Single();
        Assert.That(oil.BulkModulus, Is.EqualTo(1.5e9));
        Assert.That(oil.Viscosity, Is.TypeOf<ViscosityData.Table>());
        var regime = project.Regimes.Single(r => r.Name == Winter);
        var inlet = regime.Boundaries[Inlet];
        Assert.That(inlet.Quantity, Is.EqualTo(BoundaryQuantity.AbsolutePressure));
        Assert.That(inlet.Value, Is.EqualTo(701_325).Within(1e-6)); // 0.6 MPa gauge
        Assert.That(inlet.Supply, Is.EqualTo(new SupplyDescription("Лёгкая", 293.15)));
        var outlet = regime.Boundaries[End];
        Assert.That((outlet.Quantity, outlet.Supply), Is.EqualTo((BoundaryQuantity.WorkingVolumeFlowRate, (SupplyDescription?)null)));
        Assert.That(outlet.Value, Is.EqualTo(2500 / 3600.0).Within(1e-12));
        Assert.That(regime.EquipmentPositions[Pump], Is.EqualTo(1));
    }

    [Test]
    public void ReadsSensorErrors()
    {
        var sensors = PipelineProject.Load(ExamplePath).Description.Sensors.ToDictionary(sensor => sensor.Tag);
        var pressure = sensors["PT-1"];
        Assert.That(pressure.Location, Is.EqualTo(new SensorLocation.OnPipe(Pipe, 40_000)));
        Assert.That((pressure.IsErrorRelative, pressure.Unit, pressure.File), Is.EqualTo((false, "МПа", "PT-1.csv")));
        Assert.That(pressure.Error, Is.EqualTo(15_000).Within(1e-6));
        var flow = sensors["FT-1"];
        Assert.That(flow.Location, Is.EqualTo(new SensorLocation.AtNode(Discharge)));
        Assert.That(flow.Quantity, Is.EqualTo(SensorQuantity.WorkingVolumeFlowRate));
        Assert.That(flow.IsErrorRelative, Is.True);
        Assert.That(flow.Error, Is.EqualTo(0.005).Within(1e-12));
    }

    [Test]
    public void ReportsFileLineAndObject()
    {
        var issue = SingleError(Replace(Scheme, "внутренний диаметр: 1000 мм", "внутренний диаметр: 1000"));
        Assert.That((issue.File, issue.Line, issue.Object), Is.EqualTo((Scheme, 8, Pipe)));
        Assert.That(issue.ToString(), Does.StartWith("схема.yaml:8: НПС-1 – НПС-2: "));
    }

    [Test]
    public void CollectsErrorsFromAllFiles()
    {
        var errors = Errors(files =>
        {
            Replace(Scheme, "1000 мм", "1000")(files);
            Replace(Oils, "850 кг/м³", "850")(files);
            Replace(Regime, "20 °C", "20")(files);
        });
        Assert.That(errors.Select(error => error.File), Is.EquivalentTo(new[] { Scheme, Oils, Regime }));
    }

    [Test]
    public void CollectsSeveralErrorsFromOneFile()
    {
        var errors = Errors(files =>
        {
            Replace(Scheme, "1000 мм", "1000")(files);
            Replace(Scheme, "0.1 мм", "0.1 МПа")(files);
            Replace(Scheme, "обточка: 0 %", "обточка: 0")(files);
        });
        Assert.That(errors.Select(error => error.Line), Is.EqualTo(new int?[] { 8, 9, 14 }));
    }

    [Test]
    public void ValidatorErrorsHaveLocation()
    {
        var scheme = SingleError(Replace(Scheme, "до: НПС-2/вход", "до: нет"),
            error => error.Message.Contains("нет"));
        Assert.That((scheme.File, scheme.Line, scheme.Object), Is.EqualTo((Scheme, 5, Pipe)));
        var regime = SingleError(Replace(Regime, "подача: Лёгкая", "подача: Тяжёлая"));
        Assert.That((regime.File, regime.Line, regime.Object), Is.EqualTo((Regime, 2, Inlet)));
    }

    [Test]
    public void RejectsUnknownKey()
    {
        var issue = SingleError(Replace(Scheme, "    шаг: 500 м", "    диаметер: 500 м"));
        Assert.That((issue.File, issue.Line), Is.EqualTo((Scheme, 11)));
        Assert.That(issue.Message, Does.Contain("диаметер"));
    }

    [Test]
    public void RejectsDuplicateKeys()
    {
        var errors = Errors(files =>
        {
            Replace(Scheme, "насосы:", "  НПС-1 – НПС-2: {}\nнасосы:")(files);
            Replace(Scheme, "    шаг: 500 м", "    шаг: 500 м\n    шаг: 400 м")(files);
        });
        Assert.That(errors.Select(error => error.Line), Is.EquivalentTo(new int?[] { 12, 14 }));
        Assert.That(errors.Select(error => error.Message), Has.All.Contain("повтор"));
    }

    [TestCase(Scheme)]
    [TestCase(Oils)]
    public void ReportsMissingFile(string file) =>
        Assert.That(SingleError(files => files.Remove(file)).File, Is.EqualTo(file));

    [Test]
    public void ReportsMissingProfile()
    {
        var issue = SingleError(files => files.Remove(Profile));
        Assert.That((issue.File, issue.Line, issue.Object), Is.EqualTo((Scheme, 10, Pipe)));
        Assert.That(issue.Message, Does.Contain("НПС-1 – НПС-2.csv"));
    }

    [Test]
    public void ReportsMissingFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var result = PipelineProject.Check(path);
        Assert.That(result.Project, Is.Null);
        Assert.That(result.Issues.Single().Severity, Is.EqualTo(IssueSeverity.Error));
        Assert.That(Assert.Throws<ProjectException>(() => PipelineProject.Load(path))!.Issues, Has.Count.EqualTo(1));
    }

    [TestCase("{ от: А, до: Б")]
    [TestCase("[1, 2")]
    [TestCase("a: b: c")]
    [TestCase("\tот: А")]
    [TestCase("\"от")]
    [TestCase("*нет")]
    [TestCase("&а [*а]")]
    public void ReportsBrokenYaml(string text)
    {
        var issue = SingleError(Replace(Oils, "Лёгкая:", $"Лёгкая:\n  плохая: {text}"), error => error.File == Oils);
        Assert.That(issue.Line, Is.GreaterThan(0));
    }

    [Test]
    public void ReportsDeepNesting() =>
        SingleError(files => files[Oils] = "а: " + new string('[', 100_000));

    [TestCase("")]
    [TestCase("# пусто\n")]
    [TestCase("- один\n- два\n")]
    [TestCase("текст")]
    public void ReportsFileWithoutKeys(string text) =>
        Assert.That(Errors(files => files[Scheme] = text), Is.Not.Empty.And.All.Property("File").EqualTo(Scheme));

    [Test]
    public void ReadsConstantViscosity() =>
        Assert.That(Viscosity("12 сСт"), Is.EqualTo(new ViscosityData.Constant(12 * 1e-6)));

    [Test]
    public void ReadsTwoPointViscosity()
    {
        var law = (ViscosityData.Exponential)Viscosity("{ 50 °C: 5 сСт, 0 °C: 30 сСт }");
        Assert.That(law.Nu0 * Math.Exp(-law.K * (323.15 - law.T0)), Is.EqualTo(5e-6).Within(1e-9).Percent);
        Assert.That(law.Nu0 * Math.Exp(-law.K * (273.15 - law.T0)), Is.EqualTo(30e-6).Within(1e-9).Percent);
    }

    [TestCase("{ 0 °C: 30 сСт, 10 °C: 20 сСт, 50 °C: 5 сСт }")]
    [TestCase("{ 0 °C: 30 сСт }")]
    [TestCase("{ 0 °C: 5 сСт, 50 °C: 30 сСт }")]
    [TestCase("{ 0 °C: 30 сСт, 273.15 К: 20 сСт }")]
    public void RejectsOtherViscosityPoints(string points)
    {
        var issue = SingleError(Replace(Oils, "{ 0 °C: 30 сСт, 20 °C: 12 сСт, 50 °C: 5 сСт }", points));
        Assert.That((issue.File, issue.Object), Is.EqualTo((Oils, "Лёгкая")));
    }

    [Test]
    public void RequiresFlowKind()
    {
        var issue = SingleError(Replace(Regime, ", расход: рабочий", ""));
        Assert.That((issue.File, issue.Line, issue.Object), Is.EqualTo((Regime, 3, End)));
        Assert.That(issue.Message, Does.Contain("расход: рабочий"));
    }

    [TestCase("{ отбор: 3.6 т/ч }", BoundaryQuantity.MassFlowRate, 1.0)]
    [TestCase("{ отбор: 3600 м³/ч, расход: приведённый }", BoundaryQuantity.StandardVolumeFlowRate, 1.0)]
    [TestCase("{ отбор: 3600 м³/ч, расход: приведенный }", BoundaryQuantity.StandardVolumeFlowRate, 1.0)]
    [TestCase("{ отбор: по давлению, давление абсолютное: 1 МПа }", BoundaryQuantity.AbsolutePressure, 1e6)]
    public void ReadsOfftake(string text, BoundaryQuantity quantity, double value)
    {
        var boundary = Load(Replace(Regime, "{ отбор: 2500 м³/ч, расход: рабочий }", text)).Regimes[0].Boundaries[End];
        Assert.That((boundary.Quantity, boundary.Supply), Is.EqualTo((quantity, (SupplyDescription?)null)));
        Assert.That(boundary.Value, Is.EqualTo(value).Within(1e-9).Percent);
    }

    [Test]
    public void ReadsSupplyByFlow()
    {
        var boundary = Load(files =>
        {
            Replace(Regime, "давление избыточное: 0.6 МПа", "величина: 3600 м³/ч, расход: рабочий")(files);
            Replace(Regime, "отбор: 2500 м³/ч, расход: рабочий", "отбор: по давлению, давление избыточное: 1 МПа")(files);
        }).Regimes[0].Boundaries[Inlet];
        Assert.That(boundary.Quantity, Is.EqualTo(BoundaryQuantity.WorkingVolumeFlowRate));
        Assert.That(boundary.Value, Is.EqualTo(1).Within(1e-12));
    }

    [TestCase("{ подача: Лёгкая, температура: 20 °C }")]
    [TestCase("{ подача: Лёгкая, температура: 20 °C, давление избыточное: 1 МПа, давление абсолютное: 1 МПа }")]
    [TestCase("{ подача: Лёгкая, температура: 20 °C, давление избыточное: 1 МПа, величина: 1 кг/с }")]
    [TestCase("{ подача: Лёгкая, отбор: по давлению, температура: 20 °C, давление избыточное: 1 МПа }")]
    [TestCase("{ давление избыточное: 1 МПа }")]
    [TestCase("{ отбор: по давлению }")]
    [TestCase("{ отбор: 5 МПа }")]
    [TestCase("{ отбор: 5 кг/с, давление избыточное: 1 МПа }")]
    [TestCase("{ подача: Лёгкая, давление избыточное: 0.6 МПа }")]
    [TestCase("20 °C")]
    public void RejectsUnclearBoundary(string text)
    {
        var issue = SingleError(Replace(Regime,
            "{ подача: Лёгкая, температура: 20 °C, давление избыточное: 0.6 МПа }", text));
        Assert.That((issue.File, issue.Line, issue.Object), Is.EqualTo((Regime, 2, Inlet)));
    }

    [Test]
    public void ExplainsDecimalCommaInsideBraces()
    {
        var errors = Errors(Replace(Regime, "0.6 МПа", "0,6 МПа"));
        Assert.That(errors.Select(error => error.Message), Has.Some.Contains("кавычк"));
    }

    [Test]
    public void ReadsDecimalCommaInQuotes()
    {
        var project = Load(Replace(Regime, "0.6 МПа", "\"0,6 МПа\""));
        Assert.That(project.Regimes[0].Boundaries[Inlet].Value, Is.EqualTo(701_325).Within(1e-6));
    }

    [Test]
    public void UsesAtmosphericPressureOfScheme()
    {
        var project = Load(Replace(Scheme, "атмосферное давление: 101325 Па", "атмосферное давление: 90 кПа"));
        Assert.That(project.Regimes[0].Boundaries[Inlet].Value, Is.EqualTo(690_000).Within(1e-6));
    }

    [TestCase("{ частота: 90 % }", 0.9)]
    [TestCase("остановлен", 0)]
    public void ReadsPumpPosition(string text, double expected)
    {
        var project = Load(Replace(Regime, "{ частота: 100 % }", text));
        Assert.That(project.Regimes[0].EquipmentPositions[Pump], Is.EqualTo(expected).Within(1e-12));
    }

    [Test]
    public void ReadsValvesAndResistances()
    {
        var project = Load(files =>
        {
            Replace(Scheme, "задвижки: {}",
                "задвижки: { З-1: { от: НПС-1/вход, до: НПС-1/выход, диаметр: 500 мм } }")(files);
            Replace(Scheme, "обратные клапаны: {}",
                "обратные клапаны: { КО-1: { от: НПС-1/вход, до: НПС-1/выход, диаметр: 1 м, сопротивление: 2 } }")(files);
            Replace(Scheme, "сопротивления: {}",
                "сопротивления: { Ф-1: { от: НПС-1/вход, до: НПС-1/выход, диаметр: 1 м, сопротивление: 3 } }")(files);
            files[Regime] += "  З-1: { открытие: 30 % }\n";
        });
        Assert.That(project.Description.Equipment, Is.SupersetOf(new EquipmentDescription[]
        {
            new ValveDescription("З-1", Inlet, Discharge, 0.5), new CheckValveDescription("КО-1", Inlet, Discharge, 1, 2),
            new ResistanceDescription("Ф-1", Inlet, Discharge, 1, 3)
        }));
        Assert.That(project.Regimes[0].EquipmentPositions["З-1"], Is.EqualTo(0.3).Within(1e-12));
    }

    [Test]
    public void RejectsOpeningOfPump() =>
        Assert.That(SingleError(Replace(Regime, "частота: 100 %", "открытие: 100 %")).Object, Is.EqualTo(Pump));

    [Test]
    public void RejectsBlankValues()
    {
        Assert.That(SingleError(Replace(Regime, "частота: 100 %", "частота: ")).Object, Is.EqualTo(Pump));
        Assert.That(SingleError(Replace(Scheme, "множитель трения: 1.0", "множитель трения:")).Line, Is.EqualTo(12));
    }

    [Test]
    public void BrokenObjectsHideTheirReferences()
    {
        Assert.That(SingleError(Replace(Oils, "850 кг/м³", "850")).Object, Is.EqualTo("Лёгкая"));
        Assert.That(SingleError(Replace(Scheme, "обточка: 0 %", "обточка: 0")).Object, Is.EqualTo(Pump));
        Assert.That(SingleError(Replace(Scheme, "узлы: [НПС-1/вход, НПС-1/выход, НПС-2/вход]", "узлы: 3")).File,
            Is.EqualTo(Scheme));
    }

    [Test]
    public void SensorsFileIsOptional()
    {
        var project = Load(files => files.Remove(Sensors));
        Assert.That(project.Description.Sensors, Is.Empty);
        Assert.That(project.Warnings, Is.Empty);
    }

    [Test]
    public void FileOrderDoesNotMatter()
    {
        var project = Load(files => files[Scheme] = """
            насосы:
              НПС-1/МНА-1: { напор: [250, 0, -4.0e-6], до: НПС-1/выход, от: НПС-1/вход }
            трубы:
              вторая: { профиль: НПС-1 – НПС-2.csv, шероховатость: 0 мм, внутренний диаметр: 1 м, до: НПС-2/вход, от: НПС-1/выход }
              НПС-1 – НПС-2: { профиль: НПС-1 – НПС-2.csv, шероховатость: 0 мм, внутренний диаметр: 1 м, до: НПС-2/вход, от: НПС-1/выход }
            узлы: [НПС-2/вход, НПС-1/выход, НПС-1/вход]
            """);
        Assert.That(project.Description.Nodes, Is.EquivalentTo(new[] { Inlet, Discharge, End }));
        Assert.That(project.Description.Pipes.Select(pipe => pipe.Name), Is.EquivalentTo(new[] { Pipe, "вторая" }));
        Assert.That(project.Warnings, Is.Empty);
    }

    [Test]
    public void WarnsAboutAdditivesFile()
    {
        var warning = Load(files => files["присадки.yaml"] = "М: {}").Warnings.Single();
        Assert.That((warning.File, warning.Severity), Is.EqualTo(("присадки.yaml", IssueSeverity.Warning)));
        Assert.That(warning.Message, Is.EqualTo("присадка в расчёте не учтена"));
    }

    [Test]
    public void WarnsAboutMissingRegimes() =>
        Assert.That(Load(files => files.Remove(Regime)).Warnings.Single().Message, Does.Contain("режим"));

    [Test]
    public void FindsRegimeInDecomposedUnicode()
    {
        var project = Load(files =>
        {
            files.Remove(Regime, out var text);
            files["режимы/" + "зимний.yaml".Normalize(NormalizationForm.FormD)] = text!;
        });
        Assert.That(project.Regimes.Single().Name, Is.EqualTo("зимний".Normalize(NormalizationForm.FormC)));
    }

    [Test]
    public void MatchesNamesInDecomposedUnicode()
    {
        var project = Load(files =>
        {
            files[Oils] = files[Oils].Normalize(NormalizationForm.FormD);
            files.Remove(Profile, out var text);
            files["профиль/" + "перевал-й.csv".Normalize(NormalizationForm.FormD)] = text!;
            Replace(Scheme, "НПС-1 – НПС-2.csv", "перевал-й.csv")(files);
        });
        Assert.That(project.Description.Oils.Single().Name, Is.EqualTo("Лёгкая"));
    }

    [Test]
    public void ExplainsWrongEncoding()
    {
        _folder = new ProjectFolder();
        var windows = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        _folder.Write(Profile, windows.GetBytes("километр;отметка\n0;100\n100;100\n"));
        var issue = PipelineProject.Check(_folder.Path).Issues.Single(i => i.Severity == IssueSeverity.Error);
        Assert.That((issue.File, issue.Object), Is.EqualTo((Profile, Pipe)));
        Assert.That(issue.Message, Does.Contain("UTF-8"));
    }

    [Test]
    public void ReadsProfileWithBomAndDecimalComma()
    {
        var project = Load(files => files[Profile] = "\uFEFFкилометр;отметка\r\n0;100\r\n40,5;120,3\r\n\r\n100;100\r\n");
        var point = project.Description.Pipes[0].Profile[1];
        Assert.That(point.Coordinate, Is.EqualTo(40_500).Within(1e-9));
        Assert.That(point.Height, Is.EqualTo(120.3).Within(1e-12));
    }

    [Test]
    public void ReportsProfileLine()
    {
        var issue = SingleError(files => files[Profile] = "километр;отметка\n0;100\nсорок;120\n100;100\n");
        Assert.That((issue.File, issue.Line, issue.Object), Is.EqualTo((Profile, 3, Pipe)));
    }

    [TestCase("0;100\n40;abc\n100;100\n", 2)]
    [TestCase("0;abc\n40;1\n100;100\n", 1)]
    [TestCase("0;100;1\n100;100\n", 1)]
    [TestCase("0 км;100 м\n20;130\n100;100\n", 1)]
    public void DoesNotTakeBadPointForHeader(string text, int line) =>
        Assert.That(SingleError(files => files[Profile] = text).Line, Is.EqualTo(line));

    [Test]
    public void LimitsErrorsOfOneProfile()
    {
        var text = string.Concat(Enumerable.Range(0, 1000).Select(i => $"{i},{i}\n"));
        Assert.That(Errors(files => files[Profile] = text), Has.Length.LessThanOrEqualTo(11));
    }

    private static Action<Dictionary<string, string>> Replace(string file, string from, string to) => files =>
    {
        Assert.That(files[file], Does.Contain(from), "the example has changed");
        files[file] = files[file].Replace(from, to);
    };

    private ViscosityData Viscosity(string text) =>
        Load(Replace(Oils, "{ 0 °C: 30 сСт, 20 °C: 12 сСт, 50 °C: 5 сСт }", text)).Description.Oils[0].Viscosity;

    private PipelineProject Load(Action<Dictionary<string, string>> change)
    {
        _folder?.Dispose();
        _folder = new ProjectFolder(change);
        return PipelineProject.Load(_folder.Path);
    }

    private ProjectIssue[] Errors(Action<Dictionary<string, string>> change)
    {
        _folder?.Dispose();
        _folder = new ProjectFolder(change);
        var result = PipelineProject.Check(_folder.Path);
        var errors = result.Issues.Where(issue => issue.Severity == IssueSeverity.Error).ToArray();
        Assert.That(result.Project is null, Is.EqualTo(errors.Length > 0));
        return errors;
    }

    private ProjectIssue SingleError(Action<Dictionary<string, string>> change, Func<ProjectIssue, bool>? filter = null)
    {
        var errors = Errors(change);
        Assert.That(errors, Has.Length.EqualTo(1), string.Join("\n", errors.AsEnumerable()));
        Assert.That(filter?.Invoke(errors[0]) ?? true, Is.True, errors[0].ToString());
        return errors[0];
    }
}
