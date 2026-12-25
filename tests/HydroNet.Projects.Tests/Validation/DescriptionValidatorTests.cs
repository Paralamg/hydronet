using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Validation;

public class DescriptionValidatorTests
{
    private static readonly PipelineDescription Description = StationDescription();
    private static readonly PipeDescription MainPipe = Description.Pipes[0];
    private static readonly OilDescription Oil = Description.Oils[0];
    private static readonly SensorDescription Sensor = Description.Sensors[0];

    [Test]
    public void AcceptsStation() =>
        Assert.That(DescriptionValidator.Validate(Description, [WinterRegime()]), Is.Empty);

    [Test]
    public void RejectsUnknownNode() => AssertError(WithPipe(MainPipe with { To = "нет" }), Pipe, "«нет»");

    [Test]
    public void RejectsPipeFromNodeToItself() => AssertError(WithPipe(MainPipe with { To = MainPipe.From }), Pipe);

    [Test]
    public void RejectsDuplicateNames() => AssertError(Description with
    {
        Equipment = [((PumpDescription)Description.Equipment[0]) with { Name = Pipe }]
    }, Pipe, "повтор");

    [Test]
    public void RejectsDuplicateNodes() =>
        AssertError(Description with { Nodes = [.. Description.Nodes, Inlet] }, Inlet, "повтор");

    [Test]
    public void RejectsProfileNotIncreasing() =>
        AssertError(WithPipe(MainPipe with { Profile = [new(0, 0), new(5, 0), new(5, 1)] }), Pipe, "возраста");

    [Test]
    public void RejectsShortProfile() => AssertError(WithPipe(MainPipe with { Profile = [new(0, 0)] }), Pipe);

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsInvalidPipeNumbers(double value)
    {
        AssertError(WithPipe(MainPipe with { InnerDiameter = value }), Pipe, "диаметр");
        AssertError(WithPipe(MainPipe with { GridStep = value }), Pipe, "шаг");
        AssertError(WithPipe(MainPipe with { FrictionMultiplier = value }), Pipe, "множитель");
        AssertError(Description with { Oils = [Oil with { Density = value }] }, Oil.Name, "плотность");
    }

    [Test]
    public void AcceptsSmoothPipeOnly()
    {
        Assert.That(Errors(WithPipe(MainPipe with { Roughness = 0 })), Is.Empty);
        AssertError(WithPipe(MainPipe with { Roughness = -1e-4 }), Pipe, "шероховатость");
    }

    [Test]
    public void RejectsTooFineGrid() => AssertError(WithPipe(MainPipe with { GridStep = 1e-3 }), Pipe, "шаг");

    [TestCase(new double[0])]
    [TestCase(new double[] { 250 })]
    [TestCase(new double[] { 250, 0 })]
    [TestCase(new[] { 250, double.NaN })]
    public void RejectsPumpWithoutSlope(double[] head) => AssertError(Description with
    {
        Equipment = [((PumpDescription)Description.Equipment[0]) with { Head = head }]
    }, Pump, "напор");

    [Test]
    public void RejectsEquipmentWithoutResistance()
    {
        AssertError(WithEquipment(new ValveDescription("З-1", Inlet, Discharge, 1, 0)), "З-1");
        AssertError(WithEquipment(new CheckValveDescription("КО-1", Inlet, Discharge, 1, 0)), "КО-1");
        AssertError(WithEquipment(new ResistanceDescription("Ф-1", Inlet, Discharge, 0, 1)), "Ф-1");
    }

    [Test]
    public void RejectsIncreasingViscosity() => AssertError(
        Description with { Oils = [Oil with { Viscosity = new ViscosityData.Table(5e-6, 12e-6, 30e-6) }] },
        Oil.Name, "вязкост");

    [Test]
    public void ExplainsPropertyErrorsInRussian()
    {
        foreach (var viscosity in new ViscosityData[]
                 {
                     new ViscosityData.Table(5e-6, 12e-6, 30e-6), new ViscosityData.Constant(-1),
                     new ViscosityData.Exponential(273.15, 1e-5, -1)
                 })
            Assert.That(Errors(Description with { Oils = [Oil with { Viscosity = viscosity }] }).Single().Message,
                Does.Not.Contain("Parameter"));
    }

    [Test]
    public void RejectsSensorOutsidePipe() => AssertError(
        WithSensor(Sensor with { Location = new SensorLocation.OnPipe(Pipe, 101_000) }), "PT-1", "0–100");

    [Test]
    public void RejectsSensorAtUnknownPlace()
    {
        AssertError(WithSensor(Sensor with { Location = new SensorLocation.OnPipe("нет", 0) }), "PT-1", "«нет»");
        AssertError(WithSensor(Sensor with { Location = new SensorLocation.AtNode("нет") }), "PT-1", "«нет»");
    }

    [Test]
    public void RejectsSensorUnitOfOtherQuantity() =>
        AssertError(WithSensor(Sensor with { Unit = "м³/ч" }), "PT-1", "м³/ч");

    [Test]
    public void RejectsUnknownOil() => AssertError(Description, Inlet, "Тяжёлая",
        WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5, new("Тяжёлая", 293.15))));

    [TestCase(263.15, 1)]
    [TestCase(243.15, 1)]
    [TestCase(264.15, 0)]
    public void WarnsAboutSupplyBelowPourPoint(double temperature, int expected)
    {
        var issues = DescriptionValidator.Validate(Description, [WinterRegime()
            .With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5, new("Лёгкая", temperature)))]);
        Assert.That(issues.Count(issue => issue is { Severity: IssueSeverity.Warning, Object: Inlet } &&
                                          issue.Message.Contains("застывания")), Is.EqualTo(expected));
        Assert.That(issues, Has.Count.EqualTo(expected));
    }

    [Test]
    public void RejectsInvalidBoundaryValue()
    {
        AssertError(Description, End, "расход",
            WinterRegime().With(End, new(BoundaryQuantity.MassFlowRate, -1)));
        AssertError(Description, Inlet, "давление",
            WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 0, new("Лёгкая", 293.15))));
    }

    [Test]
    public void RejectsBoundaryAtUnknownNode() => AssertError(Description, Winter, "«нет»",
        WinterRegime().With("нет", new(BoundaryQuantity.MassFlowRate, 1)));

    [Test]
    public void RejectsRegimeWithoutPressure() => AssertError(Description, Winter, "давлени",
        WinterRegime().With(Inlet, new(BoundaryQuantity.MassFlowRate, 1, new("Лёгкая", 293.15))));

    [Test]
    public void RejectsRegimeWithoutSupply() => AssertError(Description, Winter, "подач",
        WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5)));

    [Test]
    public void RejectsPositionOfUnknownEquipment() =>
        AssertError(Description, Winter, "МНА-9", WinterRegime().WithPosition("МНА-9", 1));

    [Test]
    public void RejectsValveOpeningAboveOne() => AssertError(
        WithEquipment(new ValveDescription("З-1", Inlet, Discharge, 1)), "З-1", "открыти",
        WinterRegime().WithPosition("З-1", 1.2));

    [Test]
    public void AcceptsPumpFrequencyAboveOne() =>
        Assert.That(Errors(Description, WinterRegime().WithPosition(Pump, 1.05)), Is.Empty);

    [Test]
    public void RejectsPositionOfCheckValve() => AssertError(
        WithEquipment(new CheckValveDescription("КО-1", Inlet, Discharge, 1, 2)), "КО-1", null,
        WinterRegime().WithPosition("КО-1", 1));

    [Test]
    public void RejectsDuplicateRegimes()
    {
        var issues = DescriptionValidator.Validate(Description, [WinterRegime(), WinterRegime()]);
        Assert.That(issues.Single(issue => issue.Severity == IssueSeverity.Error).Object, Is.EqualTo(Winter));
    }

    [TestCase(5, 1)]
    [TestCase(-5, 1)]
    [TestCase(0.9, 0)]
    public void WarnsAboutElevationJump(double height, int expected)
    {
        var next = MainPipe with { Name = "вторая", From = End, To = "НПС-3", Profile = [new(0, height), new(1000, 0)] };
        var issues = DescriptionValidator.Validate(Description with
        {
            Nodes = [.. Description.Nodes, "НПС-3"], Pipes = [MainPipe, next]
        }, [WinterRegime()]);
        Assert.That(issues.Count(issue => issue is { Severity: IssueSeverity.Warning, Object: End }), Is.EqualTo(expected));
        Assert.That(issues, Has.Count.EqualTo(expected));
    }

    [Test]
    public void WarnsAboutUnconnectedNode()
    {
        var issues = DescriptionValidator.Validate(
            Description with { Nodes = [.. Description.Nodes, "лишний"] }, [WinterRegime()]);
        Assert.That(issues.Single(), Has.Property("Severity").EqualTo(IssueSeverity.Warning)
            .And.Property("Object").EqualTo("лишний"));
    }

    [Test]
    public void CollectsAllIssues()
    {
        var broken = Description with
        {
            Pipes = [MainPipe with { InnerDiameter = 0 }],
            Oils = [Oil with { Density = 0 }],
            Sensors = [Sensor with { Error = -1 }]
        };
        Assert.That(Errors(broken).Select(issue => issue.Object), Is.EquivalentTo(new[] { Pipe, "Лёгкая", "PT-1" }));
    }

    [Test]
    public void ProjectConstructorThrows()
    {
        var broken = WithPipe(MainPipe with { InnerDiameter = 0, Roughness = -1 });
        var error = Assert.Throws<ProjectException>(() => _ = new PipelineProject(broken, [WinterRegime()]))!;
        Assert.That(error.Issues, Has.Count.EqualTo(2));
        Assert.That(error.Message, Does.Contain(Pipe));
    }

    [Test]
    public void ProjectKeepsWarnings()
    {
        var project = new PipelineProject(Description with { Nodes = [.. Description.Nodes, "лишний"] }, [WinterRegime()]);
        Assert.That(project.Warnings.Single().Object, Is.EqualTo("лишний"));
    }

    private static PipelineDescription WithPipe(PipeDescription pipe) => Description with { Pipes = [pipe], Sensors = [] };

    private static PipelineDescription WithSensor(SensorDescription sensor) => Description with { Sensors = [sensor] };

    private static PipelineDescription WithEquipment(EquipmentDescription equipment) =>
        Description with { Equipment = [.. Description.Equipment, equipment] };

    private static ProjectIssue[] Errors(PipelineDescription description, OperatingRegime? regime = null) =>
        [.. DescriptionValidator.Validate(description, [regime ?? WinterRegime()])
            .Where(issue => issue.Severity == IssueSeverity.Error)];

    private static void AssertError(PipelineDescription description, string name, string? fragment = null,
        OperatingRegime? regime = null)
    {
        var errors = Errors(description, regime);
        Assert.That(errors, Has.Length.EqualTo(1), string.Join("; ", errors.Select(error => error.Message)));
        Assert.That(errors[0].Object, Is.EqualTo(name));
        if (fragment is not null)
            Assert.That(errors[0].Message, Does.Contain(fragment));
    }
}
