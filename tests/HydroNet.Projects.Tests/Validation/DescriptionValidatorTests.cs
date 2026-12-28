using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Validation;

public class DescriptionValidatorTests
{
    private const string PipeLabel = "дуга 102 «PS1-KM40»", PumpLabel = "дуга 101 «MNA-1»";
    private const string InletLabel = "узел 1 «PS1 in»", EndLabel = "узел 4 «PS2 in»", OilLabel = "нефть 1 «light»";
    private const string PointLabel = "точка данных 1 «PT-1»", RegimeLabel = "режим «winter»";

    private static readonly PipelineDescription Description = StationDescription();
    private static readonly PipeDescription MainPipe = Description.Pipes[0];
    private static readonly PumpDescription MainPump = (PumpDescription)Description.Equipment[0];
    private static readonly OilDescription Oil = Description.Oils[0];
    private static readonly DataPointDescription Point = Description.DataPoints[0];

    [Test]
    public void AcceptsStation() =>
        Assert.That(DescriptionValidator.Validate(Description, [WinterRegime()]), Is.Empty);

    [Test]
    public void RejectsUnknownNode() => AssertError(WithPipe(MainPipe with { To = 9 }), PipeLabel, "узел 9");

    [Test]
    public void RejectsPipeFromNodeToItself() => AssertError(WithPipe(MainPipe with { To = MainPipe.From }), PipeLabel);

    [Test]
    public void RejectsRepeatedIds()
    {
        AssertError(Description with { Equipment = [MainPump with { Id = FirstPipe, Name = null }] }, "дуга 102", "повтор");
        AssertError(Description with { Nodes = [.. Description.Nodes, new(Inlet)] }, "узел 1", "повтор");
        AssertError(Description with { Oils = [Oil, Oil] }, OilLabel, "повтор");
        AssertError(Description with { DataPoints = [Point, Point] }, PointLabel, "повтор");
        AssertError(Description with { Profiles = [Description.Profiles[0], Description.Profiles[0]] }, "профиль 1", "повтор");
    }

    [Test]
    public void NodeAndArcMayShareId() =>
        Assert.That(Errors(Description with { Equipment = [MainPump with { Id = Inlet }] }), Is.Empty);

    [TestCase(0)]
    [TestCase(-5)]
    public void RejectsNonPositiveId(long id) =>
        AssertError(Description with { Equipment = [MainPump with { Id = id, Name = null }] }, $"дуга {id}", "id");

    [Test]
    public void RejectsProfileNotIncreasing() =>
        AssertError(Description.WithProfile(new(0, 0), new(5, 0), new(5, 1)), "профиль 1", "возраста");

    [Test]
    public void RejectsShortProfile() => AssertError(Description.WithProfile(new ElevationPoint(0, 0)), "профиль 1");

    [Test]
    public void RejectsUnknownProfile() => AssertError(WithPipe(MainPipe with { Profile = 9 }), PipeLabel, "профиль 9");

    [TestCase(-1, 40_000)]
    [TestCase(0, 100_001)]
    [TestCase(40_000, 40_000)]
    [TestCase(40_000, 0)]
    [TestCase(double.NaN, 40_000)]
    public void RejectsBadPartOfProfile(double start, double end) =>
        AssertError(WithPipe(MainPipe with { Start = start, End = end }), PipeLabel, "0–100000");

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsInvalidPipeNumbers(double value)
    {
        AssertError(WithPipe(MainPipe with { InnerDiameter = value }), PipeLabel, "диаметр");
        AssertError(WithPipe(MainPipe with { GridStep = value }), PipeLabel, "шаг");
        AssertError(WithPipe(MainPipe with { FrictionMultiplier = value }), PipeLabel, "множитель");
        AssertError(Description with { Oils = [Oil with { Density = value }] }, OilLabel, "плотность");
    }

    [Test]
    public void AcceptsSmoothPipeOnly()
    {
        Assert.That(Errors(WithPipe(MainPipe with { Roughness = 0 })), Is.Empty);
        AssertError(WithPipe(MainPipe with { Roughness = -1e-4 }), PipeLabel, "шероховатость");
    }

    [Test]
    public void RejectsTooFineGrid() => AssertError(WithPipe(MainPipe with { GridStep = 1e-3 }), PipeLabel, "шаг");

    [TestCase(new double[0])]
    [TestCase(new double[] { 250 })]
    [TestCase(new double[] { 250, 0 })]
    [TestCase(new[] { 250, double.NaN })]
    public void RejectsPumpWithoutSlope(double[] head) =>
        AssertError(Description with { Equipment = [MainPump with { Head = head }] }, PumpLabel, "напор");

    [Test]
    public void RejectsEquipmentWithoutResistance()
    {
        AssertError(WithEquipment(new ValveDescription(7, Inlet, Discharge, 1, 0)), "дуга 7");
        AssertError(WithEquipment(new CheckValveDescription(7, Inlet, Discharge, 1, 0)), "дуга 7");
        AssertError(WithEquipment(new ResistanceDescription(7, Inlet, Discharge, 0, 1)), "дуга 7");
    }

    [Test]
    public void ExplainsPropertyErrorsInRussian()
    {
        foreach (var viscosity in new ViscosityData[]
                 {
                     new ViscosityData.Table(5e-6, 12e-6, 30e-6), new ViscosityData.Constant(-1),
                     new ViscosityData.Exponential(273.15, 1e-5, -1)
                 })
        {
            var error = Errors(Description with { Oils = [Oil with { Viscosity = viscosity }] }).Single();
            Assert.That(error.Message, Does.Not.Contain("Parameter"));
            Assert.That(error.Object, Is.EqualTo(OilLabel));
        }
    }

    [Test]
    public void RejectsDataPointAtUnknownPlace()
    {
        AssertError(WithPoint(Point with { Location = new DataPointLocation.AtNode(9) }), PointLabel, "узел 9");
        AssertError(WithPoint(new(1, new DataPointLocation.OnArc(9), DataPointQuantity.MassFlowRate, 1, false, "PT-1")),
            PointLabel, "дуга 9");
    }

    [Test]
    public void BindsFlowToArcAndStateToNode()
    {
        AssertError(WithPoint(Point with { Quantity = DataPointQuantity.MassFlowRate }), PointLabel, "дуге");
        AssertError(WithPoint(Point with { Location = new DataPointLocation.OnArc(FirstPipe) }), PointLabel, "узлу");
    }

    [Test]
    public void BindsPositionToItsEquipment()
    {
        DataPointDescription Position(DataPointQuantity quantity, DataPointLocation location) => new(1, location, quantity, 0, false, "PT-1");
        var pump = new DataPointLocation.OnArc(Pump);
        var pipe = new DataPointLocation.OnArc(FirstPipe);
        var node = new DataPointLocation.AtNode(Middle);
        var valve = new ValveDescription(7, Inlet, Discharge, 0.5);
        Assert.That(Errors(WithPoint(Position(DataPointQuantity.Frequency, pump))), Is.Empty);
        Assert.That(Errors(WithEquipment(valve) with
            { DataPoints = [Position(DataPointQuantity.Opening, new DataPointLocation.OnArc(7))] }), Is.Empty);
        AssertError(WithEquipment(valve) with
            { DataPoints = [Position(DataPointQuantity.Frequency, new DataPointLocation.OnArc(7))] }, PointLabel, "насос");
        AssertError(WithPoint(Position(DataPointQuantity.Opening, pump)), PointLabel, "задвижк");
        AssertError(WithPoint(Position(DataPointQuantity.Frequency, pipe)), PointLabel, "насос");
        AssertError(WithPoint(Position(DataPointQuantity.Frequency, node)), PointLabel, "дуге");
        AssertError(WithPoint(Position(DataPointQuantity.Frequency, new DataPointLocation.OnArc(9))), PointLabel, "дуга 9");
        AssertError(WithPoint(Position(DataPointQuantity.Frequency, pump) with { Error = 0.1 }), PointLabel, "погрешность");
    }

    [Test]
    public void RejectsInvalidDataPointLimits()
    {
        AssertError(WithPoint(Point with { MaxGap = 0 }), PointLabel, "max_gap");
        AssertError(WithPoint(Point with { Min = 5, Max = 5 }), PointLabel, "min");
        AssertError(WithPoint(Point with { Min = double.NaN }), PointLabel, "min");
        Assert.That(Errors(Description with { DefaultMaxGap = -1 }).Single().Message, Does.Contain("default_max_gap"));
    }

    [Test]
    public void RejectsUnknownOil() => AssertError(Description, InletLabel, "нефть 9",
        WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5, new(9, 293.15))));

    [TestCase(263.15, 1)]
    [TestCase(243.15, 1)]
    [TestCase(264.15, 0)]
    public void WarnsAboutSupplyBelowPourPoint(double temperature, int expected)
    {
        var issues = DescriptionValidator.Validate(Description, [WinterRegime()
            .With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5, new(Light, temperature)))]);
        Assert.That(issues.Count(issue => issue is { Severity: IssueSeverity.Warning, Object: InletLabel } &&
                                          issue.Message.Contains("застывания")), Is.EqualTo(expected));
        Assert.That(issues, Has.Count.EqualTo(expected));
    }

    [Test]
    public void RejectsInvalidBoundaryValue()
    {
        AssertError(Description, EndLabel, "расход", WinterRegime().With(End, new(BoundaryQuantity.MassFlowRate, -1)));
        AssertError(Description, InletLabel, "давление",
            WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 0, new(Light, 293.15))));
    }

    [Test]
    public void BoundaryMustMatchNodeType()
    {
        AssertError(Description, "узел 9", "неизвестн", WinterRegime().With(9, new(BoundaryQuantity.MassFlowRate, 1)));
        AssertError(Description, "узел 3", "junction", WinterRegime().With(Middle, new(BoundaryQuantity.MassFlowRate, 1)));
        AssertError(Description, EndLabel, "нефть",
            WinterRegime().With(End, new(BoundaryQuantity.MassFlowRate, 1, new(Light, 293.15))));
        AssertError(Description, InletLabel, "нефть", WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5)));
    }

    [Test]
    public void EverySupplyAndOfftakeNeedsBoundary() => AssertError(Description, EndLabel, "winter",
        WinterRegime() with { Boundaries = WinterRegime().Boundaries.Where(pair => pair.Key != End).ToDictionary() });

    [Test]
    public void RejectsRegimeWithoutPressure() => AssertError(Description, RegimeLabel, "давлени",
        WinterRegime().With(Inlet, new(BoundaryQuantity.MassFlowRate, 1, new(Light, 293.15))));

    [Test]
    public void RejectsRegimeWithoutSupply() => AssertError(Description.WithType(Inlet, NodeType.Offtake), RegimeLabel, "подач",
        WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5)));

    [Test]
    public void RejectsBadPositions()
    {
        AssertError(Description, "дуга 9", "неизвестн", WinterRegime().WithPosition(9, 1));
        AssertError(Description, PipeLabel, null, WinterRegime().WithPosition(FirstPipe, 1));
        AssertError(Description, PumpLabel, "частота", WinterRegime().WithPosition(Pump, -1));
        AssertError(WithEquipment(new ValveDescription(7, Inlet, Discharge, 1)), "дуга 7", "открыти",
            WinterRegime().WithPosition(7, 1.2));
        AssertError(WithEquipment(new CheckValveDescription(7, Inlet, Discharge, 1, 2)), "дуга 7", null,
            WinterRegime().WithPosition(7, 1));
        Assert.That(Errors(Description, WinterRegime().WithPosition(Pump, 1.05)), Is.Empty);
    }

    [Test]
    public void RejectsDuplicateRegimes() => Assert.That(
        DescriptionValidator.Validate(Description, [WinterRegime(), WinterRegime()]).Single().Object, Is.EqualTo(RegimeLabel));

    [TestCase("winter", "Winter")]
    [TestCase("\u0439", "\u0438\u0306")] // a composed and a decomposed letter
    public void RejectsRegimesWithSameFileName(string first, string second)
    {
        var issues = DescriptionValidator.Validate(Description,
            [WinterRegime() with { Name = first }, WinterRegime() with { Name = second }]);
        Assert.That(issues.Single().Message, Does.Contain("повтор"));
    }

    [TestCase(0)]
    [TestCase(1e6)]
    public void AcceptsRoundingAtProfileEnds(double offset)
    {
        var end = offset + (0.1 + 0.2) * 1000; // 300.00000000000006 for a profile that ends at 300 m
        var description = Description.WithProfile(new(offset, 0), new(offset + 300, 3)) with
        {
            Pipes = [MainPipe with { Start = offset - 1e-9, End = end }, Description.Pipes[1] with { Start = null, End = end }]
        };
        Assert.That(Errors(description), Is.Empty);
        Assert.That(description.Pipes[0].Cut(description.Profiles[0].Points),
            Is.EqualTo(new ElevationPoint[] { new(offset, 0), new(offset + 300, 3) }));
    }

    [Test]
    public void WarnsAboutHiddenUnitSlips()
    {
        AssertWarning(Description with { AtmosphericPressure = 101.325 }, WinterRegime(), null, "атмосферное давление");
        // Celsius instead of kelvins in the reference temperature: 12 cSt turn into 0.003 cSt.
        AssertWarning(Description with { Oils = [Oil with { Viscosity = new ViscosityData.Exponential(20, 12e-6, 0.03) }] },
            WinterRegime(), OilLabel, "вязкость");
        AssertWarning(Description with { Equipment = [MainPump with { Head = [250, 0, -4e-6] }] }, WinterRegime(), PumpLabel, "напор");
        AssertWarning(Description.WithProfile(new(0, 100), new(60, 250), new(100, 100)) with
        {
            Pipes = [MainPipe with { Start = 0, End = 40 }, Description.Pipes[1] with { Start = 40, End = 100 }]
        }, WinterRegime(), "профиль 1", "координат");
        var celsius = WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 7e5, new(Light, 20)));
        AssertWarning(Description with { Oils = [Oil with { Viscosity = new ViscosityData.Constant(12e-6) }] }, celsius,
            InletLabel, "СИ");
        // The viscosity table is undefined there, so this is an error that names the temperature in kelvins.
        var error = DescriptionValidator.Validate(Description, [celsius]).Single();
        Assert.That(error.Severity, Is.EqualTo(IssueSeverity.Error));
        Assert.That(error.Message, Does.Contain("20 К"));
    }

    [Test]
    public void WarnsAboutImplausibleUnits()
    {
        // The usual slips: millimetres, degrees Celsius, centistokes, megapascals, cubic metres per hour, per cent.
        AssertWarning(WithPipe(MainPipe with { InnerDiameter = 1000 }), WinterRegime(), PipeLabel, "диаметр");
        AssertWarning(WithPipe(MainPipe with { Roughness = 0.1 }), WinterRegime(), PipeLabel, "шероховатость");
        AssertWarning(Description with { Oils = [Oil with { Viscosity = new ViscosityData.Constant(12) }] }, WinterRegime(),
            OilLabel, "вязкость");
        AssertWarning(Description with { Oils = [Oil with { Density = 0.85 }] }, WinterRegime(), OilLabel, "плотность");
        AssertWarning(Description with { Oils = [Oil with { PourPoint = 10 }] }, WinterRegime(), OilLabel, "застывания");
        AssertWarning(Description, WinterRegime().With(Inlet, new(BoundaryQuantity.AbsolutePressure, 0.7, new(Light, 293.15))),
            InletLabel, "давление");
        AssertWarning(Description, WinterRegime().With(End, new(BoundaryQuantity.WorkingVolumeFlowRate, 2500)), EndLabel, "расход");
        AssertWarning(Description, WinterRegime().WithPosition(Pump, 50), PumpLabel, "частота");
    }

    [TestCase(5, 1)]
    [TestCase(-5, 1)]
    [TestCase(0.9, 0)]
    public void WarnsAboutElevationJump(double height, int expected)
    {
        var issues = DescriptionValidator.Validate(Description with
        {
            Nodes = [.. Description.Nodes, new(5)],
            Pipes = [.. Description.Pipes, new PipeDescription(104, End, 5, 1, 1e-4, 2)],
            Profiles = [.. Description.Profiles, new(2, [new(0, height), new(1000, 0)])]
        }, [WinterRegime()]);
        Assert.That(issues.Count(issue => issue is { Severity: IssueSeverity.Warning, Object: EndLabel }), Is.EqualTo(expected));
        Assert.That(issues, Has.Count.EqualTo(expected));
    }

    [Test]
    public void WarnsAboutUnconnectedNode()
    {
        var project = new PipelineProject(Description with { Nodes = [.. Description.Nodes, new(5)] }, [WinterRegime()]);
        Assert.That(project.Warnings.Single().Object, Is.EqualTo("узел 5"));
    }

    [Test]
    public void ProjectConstructorThrowsAllErrors()
    {
        var broken = WithPipe(MainPipe with { InnerDiameter = 0 }) with
        {
            Oils = [Oil with { Density = 0 }], DataPoints = [Point with { Error = -1 }]
        };
        var error = Assert.Throws<ProjectException>(() => _ = new PipelineProject(broken, [WinterRegime()]))!;
        Assert.That(error.Issues.Select(issue => issue.Object), Is.EquivalentTo(new[] { PipeLabel, OilLabel, PointLabel }));
        Assert.That(error.Issues.Select(issue => issue.File), Is.All.Null);
        Assert.That(error.Message, Does.Contain(PipeLabel));
    }

    private static PipelineDescription WithPipe(PipeDescription pipe) => Description with { Pipes = [pipe, Description.Pipes[1]] };

    private static PipelineDescription WithPoint(DataPointDescription point) => Description with { DataPoints = [point] };

    private static PipelineDescription WithEquipment(EquipmentDescription equipment) =>
        Description with { Equipment = [.. Description.Equipment, equipment] };

    private static ProjectIssue[] Errors(PipelineDescription description, OperatingRegime? regime = null) =>
        [.. DescriptionValidator.Validate(description, [regime ?? WinterRegime()])
            .Where(issue => issue.Severity == IssueSeverity.Error)];

    private static void AssertError(PipelineDescription description, string label, string? fragment = null,
        OperatingRegime? regime = null)
    {
        var errors = Errors(description, regime);
        Assert.That(errors, Has.Length.EqualTo(1), string.Join("; ", errors.Select(error => error.ToString())));
        Assert.That(errors[0].Object, Is.EqualTo(label));
        if (fragment is not null)
            Assert.That(errors[0].Message, Does.Contain(fragment));
    }

    private static void AssertWarning(PipelineDescription description, OperatingRegime regime, string? label, string fragment)
    {
        var issue = DescriptionValidator.Validate(description, [regime]).Single();
        Assert.That((issue.Severity, issue.Object), Is.EqualTo((IssueSeverity.Warning, label)));
        Assert.That(issue.Message, Does.Contain(fragment));
    }
}
