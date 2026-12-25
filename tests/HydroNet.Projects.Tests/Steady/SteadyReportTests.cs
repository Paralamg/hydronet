using System.Globalization;
using System.Text.Json;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Steady;

public class SteadyReportTests
{
    private static readonly SteadyResult Result = new("зимний", 101_325,
        [new("НПС-1|вход", 701_325, 293.15, 590.5), new("НПС-2/вход", 1_101_325, 293.15, -590.5)],
        [new("НПС-1 – НПС-2", 590.5, 2500 / 3600.0, 2_601_325, 1_101_325, 901_325, 60_500)],
        [new("НПС-1/МНА-1", -1e-12, 1.9e6, true)],
        [new("PT-1", SensorQuantity.GaugePressure, 1.234e6), new("T-1", SensorQuantity.Temperature, 263.15)],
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
            Assert.That(text, Does.Contain("| НПС-1 – НПС-2 | 2500.0 | 2125.8 | 2.500 | 1.000 | 0.800 | 60.5 |"));
            Assert.That(text, Does.Contain("| PT-1 | давление избыточное | 1.234 | МПа |"));
            Assert.That(text, Does.Contain("| T-1 | температура | -10.0 | °C |"));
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
        Assert.That(text, Does.Contain(@"НПС-1\|вход"));
        Assert.That(text, Does.Not.Contain("| -0"));
        Assert.That(SteadyReport.ToMarkdown(Result with { Sensors = [] }), Does.Not.Contain("Датчики"));
    }

    [Test]
    public void JsonRoundTrips()
    {
        var result = SteadyCalculation.Run(Station(), Winter);
        var root = JsonDocument.Parse(SteadyReport.ToJson(result)).RootElement;
        Assert.That(root.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(root.GetProperty("regime").GetString(), Is.EqualTo(Winter));
        Assert.That(root.GetProperty("atmosphericPressure").GetDouble(), Is.EqualTo(result.AtmosphericPressure));
        var nodes = root.GetProperty("nodes").EnumerateArray().Select(node => new NodeState(
            node.GetProperty("name").GetString()!, node.GetProperty("pressure").GetDouble(),
            node.GetProperty("temperature").GetDouble(), node.GetProperty("externalMassFlowRate").GetDouble()));
        Assert.That(nodes, Is.EqualTo(result.Nodes));
        var pipe = root.GetProperty("pipes")[0];
        Assert.That(pipe.GetProperty("minPressurePosition").GetDouble(), Is.EqualTo(result.Pipes[0].MinPressurePosition));
        Assert.That(root.GetProperty("equipment")[0].GetProperty("isClosed").GetBoolean(), Is.False);
        var sensor = root.GetProperty("sensors")[0];
        Assert.That(sensor.GetProperty("quantity").GetString(), Is.EqualTo("gaugePressure"));
        Assert.That(sensor.GetProperty("value").GetDouble(), Is.EqualTo(result.Sensors[0].Value));
        Assert.That(root.GetProperty("notes").GetArrayLength(), Is.EqualTo(result.Notes.Count));
    }

    [Test]
    public void JsonKeepsCyrillicReadable() =>
        Assert.That(SteadyReport.ToJson(Result), Does.Contain("НПС-1 – НПС-2"));
}
