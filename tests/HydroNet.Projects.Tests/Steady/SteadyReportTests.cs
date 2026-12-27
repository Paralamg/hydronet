using System.Globalization;
using System.Text.Json;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Validation;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Steady;

public class SteadyReportTests
{
    private static readonly SteadyResult Result = new("winter", 101_325,
        [new(1, "PS1|in", 701_325, 293.15, 590.5), new(2, null, 1_101_325, 293.15, -590.5)],
        [new(102, "PS1-PS2", 590.5, 2500 / 3600.0, 2_601_325, 1_101_325, 901_325, 60_500)],
        [new(101, "МНА-1", -1e-12, 1.9e6, true)],
        [new(1, "PT-1", DataPointQuantity.GaugePressure, 1.234e6), new(2, null, DataPointQuantity.Temperature, 263.15),
            new(3, null, DataPointQuantity.Frequency, 0.9), new(4, null, DataPointQuantity.Opening, 0.25)],
        ["теплообмен с грунтом не учтён"]);

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public void MarkdownUsesEngineeringUnits(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var text = SteadyReport.ToMarkdown(Result);
            Assert.That(text, Does.Contain("МПа").And.Contain("м³/ч").And.Contain("км"));
            Assert.That(text, Does.Contain("| 102 | PS1-PS2 | 2500.0 | 2125.8 | 2.500 | 1.000 | 0.800 | 60.5 |"));
            Assert.That(text, Does.Contain("| 1 | PT-1 | давление избыточное | 1.234 | МПа |"));
            Assert.That(text, Does.Contain("| 2 |  | температура | -10.0 | °C |"));
            Assert.That(text, Does.Contain("| 3 |  | частота | 0.900 | доля |"));
            Assert.That(text, Does.Contain("| 4 |  | открытие | 0.250 | доля |"));
            Assert.That(text, Does.Contain("теплообмен с грунтом не учтён"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void MarkdownKeepsTables()
    {
        var text = SteadyReport.ToMarkdown(Result);
        Assert.That(text, Does.Contain(@"PS1\|in"));
        Assert.That(text, Does.Not.Contain("| -0"));
        Assert.That(SteadyReport.ToMarkdown(Result with { DataPoints = [] }), Does.Not.Contain("Точки данных"));
    }

    [TestCase("MNA\n1")]
    [TestCase("MNA\r\n1")]
    [TestCase("MNA\t1")]
    public void MarkdownKeepsNamesOnOneLine(string name)
    {
        var text = SteadyReport.ToMarkdown(Result with { Regime = name, Equipment = [Result.Equipment[0] with { Name = name }] });
        Assert.That(text, Does.Contain("| 101 | MNA 1 |").And.Contain("«MNA 1»"));

        var description = StationDescription();
        var check = CheckReport.ToMarkdown(new ProjectCheckResult(null, DescriptionValidator.Validate(description with
        {
            Equipment = [(PumpDescription)description.Equipment[0] with { Name = name, ImpellerReduction = 2 }]
        }, [WinterRegime()])));
        Assert.That(check, Does.Contain("дуга 101 «MNA 1»"));
    }

    [Test]
    public void JsonRoundTrips()
    {
        var result = SteadyCalculation.Run(Station(), Winter);
        var root = JsonDocument.Parse(SteadyReport.ToJson(result)).RootElement;
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("regime").GetString(), Is.EqualTo(Winter));
        Assert.That(root.GetProperty("atmospheric_pressure").GetDouble(), Is.EqualTo(result.AtmosphericPressure));
        var nodes = root.GetProperty("nodes").EnumerateArray().Select(node => new NodeState(
            node.GetProperty("id").GetInt64(), node.GetProperty("name").GetString(), node.GetProperty("pressure").GetDouble(),
            node.GetProperty("temperature").GetDouble(), node.GetProperty("external_mass_flow_rate").GetDouble()));
        Assert.That(nodes, Is.EqualTo(result.Nodes));
        var pipe = root.GetProperty("pipes")[0];
        Assert.That(pipe.GetProperty("min_pressure_position").GetDouble(), Is.EqualTo(result.Pipes[0].MinPressurePosition));
        Assert.That(root.GetProperty("equipment")[0].GetProperty("is_closed").GetBoolean(), Is.False);
        var sensor = root.GetProperty("data_points")[0];
        Assert.That(sensor.GetProperty("quantity").GetString(), Is.EqualTo("gauge_pressure"));
        Assert.That(sensor.GetProperty("value").GetDouble(), Is.EqualTo(result.DataPoints[0].Value));
        Assert.That(root.GetProperty("notes").GetArrayLength(), Is.EqualTo(result.Notes.Count));
    }

    [Test]
    public void JsonKeepsCyrillicReadable() =>
        Assert.That(SteadyReport.ToJson(Result), Does.Contain("МНА-1"));
}
