using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Tests.Files;
using HydroNet.Projects.Tests.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Steady;

public class SteadyCalculationTests
{
    private const double Offtake = 2500 / 3600.0;

    [Test]
    public void MatchesPoiseuille()
    {
        // Laminar flow, Re = 150: dp = 128 * mu * L * Q / (pi * d^4).
        var result = SteadyCalculation.Run(SinglePipe(), "базовый");
        var expected = 128 * (850 * 1e-4) * 100 * (1 / 850.0) / (Math.PI * Math.Pow(0.1, 4)); // 4074.4 Pa
        Assert.That(result.Pipes[0].InletPressure - result.Pipes[0].OutletPressure, Is.EqualTo(expected).Within(0.1).Percent);
        Assert.That(result.Pipes[0].MassFlowRate, Is.EqualTo(1).Within(1e-6));
        Assert.That(result.Pipes[0].WorkingVolumeFlowRate, Is.EqualTo(1 / 850.0).Within(1e-9));
    }

    [Test]
    public void MatchesHandBuiltNetwork()
    {
        var result = SteadyCalculation.Run(Station(), Winter);
        var massFlow = -Node(result, End).ExternalMassFlowRate;

        var passport = new OilPassport(1, 1, 850, 101325, 1.5e9, new ViscosityData.Table(30e-6, 12e-6, 5e-6), null, 263.15, 0);
        var properties = new OilPropertiesModel([passport]);
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, 701_325, new OilMixture([(passport, 1)]), 293.15));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(ConsumerModel.FromMassFlowRate(4, massFlow));
        graph.AddArc(new PumpModel(5, [250, 0, -4e-6]), 1, 2);
        graph.AddArc(new PipeModel(6, new PipeGeometry(40_000, 1, 1e-4, 500, [new(0, 0), new(40_000, 100)])), 2, 3);
        graph.AddArc(new PipeModel(7, new PipeGeometry(60_000, 1, 1e-4, 500,
            [new(0, 100), new(20_000, 150), new(60_000, 0)])), 3, 4);
        new StaticSolver(new GraphInitializer(properties), new HydraulicSolver(), new TransportSolver(properties)).Solve(graph);

        foreach (var (name, id) in new[] { (Inlet, 1), (Discharge, 2), (End, 4) })
            Assert.That(Node(result, name).Pressure, Is.EqualTo(graph.GetNode(id).Model!.CalcFlow.Pressure).Within(1), name);
        Assert.That(result.Sensors.Single().Value + 101_325, Is.EqualTo(graph.GetNode(3).Model!.CalcFlow.Pressure).Within(1));
    }

    [Test]
    public void FilesGiveSameResultAsCode()
    {
        // The example has more profile points and a heat capacity.
        var description = StationDescription();
        var pipe = description.Pipes[0] with
        {
            Profile = [new(0, 100), new(20_000, 130), new(40_000, 180), new(60_000, 250), new(80_000, 160), new(100_000, 100)]
        };
        var oil = description.Oils[0] with { HeatCapacity = 2000 };
        var code = SteadyCalculation.Run(new PipelineProject(description with { Pipes = [pipe], Oils = [oil] }, [WinterRegime()]), Winter);
        var files = SteadyCalculation.Run(PipelineProject.Load(ProjectFolder.ExamplePath), Winter);
        Assert.That(files.Nodes.Select(node => node.Name), Is.EqualTo(code.Nodes.Select(node => node.Name)));
        Assert.That(files.Nodes.Select(node => node.Pressure), Is.EqualTo(code.Nodes.Select(node => node.Pressure)).Within(1e-3));
    }

    [Test]
    public void KeepsWorkingVolumeFlow()
    {
        var node = Node(SteadyCalculation.Run(Station(), Winter), End);
        var density = 850 * (1 + (node.Pressure - 101_325) / 1.5e9);
        Assert.That(-node.ExternalMassFlowRate / density, Is.EqualTo(Offtake).Within(1e-4).Percent);
        Assert.That(-node.ExternalMassFlowRate, Is.Not.EqualTo(850 * Offtake).Within(1e-3));
    }

    [Test]
    public void KeepsStandardVolumeFlow()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.StandardVolumeFlowRate, Offtake));
        var node = Node(Run(StationDescription(), regime), End);
        Assert.That(-node.ExternalMassFlowRate, Is.EqualTo(Offtake * 850).Within(1e-6).Percent);
    }

    [Test]
    public void StandardVolumeFlowUsesMixtureOfOfftake()
    {
        // Two equal mass flows of 850 and 900 kg/m3 meet: the mixture has the mean specific volume.
        var viscosity = new ViscosityData.Constant(1e-5);
        PipeDescription Branch(string name, string from, string to) => new(name, from, to, 0.5, 0, [new(0, 0), new(1000, 0)]);
        var description = new PipelineDescription(["А", "Б", "В", "Г"],
            [Branch("1", "А", "В"), Branch("2", "Б", "В"), Branch("3", "В", "Г")], [],
            [new("Л", 850, viscosity, 260), new("Т", 900, viscosity, 260)], []);
        var regime = new OperatingRegime("смесь", new Dictionary<string, BoundaryCondition>
        {
            ["А"] = new(BoundaryQuantity.MassFlowRate, 50, new("Л", 293.15)),
            ["Б"] = new(BoundaryQuantity.AbsolutePressure, 1e6, new("Т", 293.15)),
            ["Г"] = new(BoundaryQuantity.StandardVolumeFlowRate, 0.1)
        }, new Dictionary<string, double>());
        var result = SteadyCalculation.Run(new PipelineProject(description, [regime]), "смесь");
        // 50/850 + (m - 50)/900 = 0.1
        Assert.That(-Node(result, "Г").ExternalMassFlowRate, Is.EqualTo(50 + 900 * (0.1 - 50 / 850.0)).Within(1e-6).Percent);
    }

    [Test]
    public void SupplyByVolumeUsesItsOwnDensity()
    {
        var regime = WinterRegime()
            .With(Inlet, new(BoundaryQuantity.WorkingVolumeFlowRate, Offtake, new("Лёгкая", 293.15)))
            .With(End, new(BoundaryQuantity.AbsolutePressure, 3e6));
        var node = Node(Run(StationDescription(), regime), Inlet);
        Assert.That(node.ExternalMassFlowRate / (850 * (1 + (node.Pressure - 101_325) / 1.5e9)),
            Is.EqualTo(Offtake).Within(1e-4).Percent);
    }

    [Test]
    public void AcceptsZeroVolumeFlow()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.WorkingVolumeFlowRate, 0));
        Assert.That(Node(Run(StationDescription(), regime), End).ExternalMassFlowRate, Is.EqualTo(0).Within(1e-9));
    }

    [TestCase(0)]
    [TestCase(500_000)]
    public void FindsPressureMinimumAtSummit(double offset)
    {
        var description = StationDescription();
        var pipe = description.Pipes[0];
        var shifted = pipe with { Profile = [.. pipe.Profile.Select(p => new ElevationPoint(p.Coordinate + offset, p.Height))] };
        var sensor = description.Sensors[0] with { Location = new SensorLocation.OnPipe(Pipe, offset + 40_000) };
        var state = Run(description with { Pipes = [shifted], Sensors = [sensor] }, WinterRegime()).Pipes.Single();
        Assert.That(state.MinPressurePosition, Is.EqualTo(offset + 60_000).Within(500));
        Assert.That(state.MinPressure, Is.LessThan(state.OutletPressure).And.LessThan(state.InletPressure).And.GreaterThan(0));
    }

    [Test]
    public void SensorShowsGaugePressure()
    {
        var gauge = StationDescription().Sensors[0];
        var absolute = gauge with { Tag = "PT-2", Quantity = SensorQuantity.AbsolutePressure };
        var sensors = Run(StationDescription() with { Sensors = [gauge, absolute] }, WinterRegime()).Sensors;
        Assert.That(sensors.Select(sensor => sensor.Tag), Is.EqualTo(new[] { "PT-1", "PT-2" }));
        Assert.That(sensors[1].Value - sensors[0].Value, Is.EqualTo(101_325).Within(1e-6));
    }

    [Test]
    public void SensorsShowAllQuantities()
    {
        SensorDescription Sensor(string tag, SensorLocation place, SensorQuantity quantity, string unit) =>
            new(tag, place, quantity, unit, 0.01, true);
        var middle = new SensorLocation.OnPipe(Pipe, 40_000);
        var result = Run(StationDescription() with
        {
            Sensors =
            [
                Sensor("G", middle, SensorQuantity.MassFlowRate, "т/ч"),
                Sensor("Gend", new SensorLocation.OnPipe(Pipe, 100_000), SensorQuantity.MassFlowRate, "т/ч"),
                Sensor("Gin", new SensorLocation.AtNode(Inlet), SensorQuantity.MassFlowRate, "т/ч"),
                Sensor("Gout", new SensorLocation.AtNode(Discharge), SensorQuantity.MassFlowRate, "т/ч"),
                Sensor("Q", new SensorLocation.AtNode(End), SensorQuantity.WorkingVolumeFlowRate, "м³/ч"),
                Sensor("Q20", middle, SensorQuantity.StandardVolumeFlowRate, "м³/ч"),
                Sensor("T", middle, SensorQuantity.Temperature, "°C"),
                Sensor("D", middle, SensorQuantity.Density, "кг/м³"),
                Sensor("V", middle, SensorQuantity.KinematicViscosity, "сСт")
            ]
        }, WinterRegime());
        var values = result.Sensors.ToDictionary(sensor => sensor.Tag, sensor => sensor.Value);
        var mass = -Node(result, End).ExternalMassFlowRate;
        foreach (var tag in new[] { "G", "Gend", "Gin", "Gout" })
            Assert.That(values[tag], Is.EqualTo(mass).Within(1e-6), tag);
        Assert.That(values["Q"], Is.EqualTo(Offtake).Within(1e-4).Percent);
        Assert.That(values["Q20"], Is.EqualTo(mass / 850).Within(1e-9));
        Assert.That(values["T"], Is.EqualTo(293.15).Within(1e-6));
        Assert.That(values["D"], Is.InRange(850, 860));
        Assert.That(values["V"], Is.EqualTo(12e-6).Within(0.01).Percent);
    }

    [Test]
    public void PipeSensorKeepsDirectionOfReversedFlow()
    {
        var description = StationDescription();
        var reversed = description.Pipes[0] with { From = End, To = Discharge, Profile = [new(0, 0), new(100_000, 0)] };
        var sensor = description.Sensors[0] with { Quantity = SensorQuantity.MassFlowRate, Unit = "т/ч" };
        var result = Run(description with { Pipes = [reversed], Sensors = [sensor] }, WinterRegime());
        Assert.That(result.Sensors[0].Value, Is.EqualTo(Node(result, End).ExternalMassFlowRate).Within(1e-6).And.LessThan(0));
    }

    [Test]
    public void ResultDoesNotDependOnOrder()
    {
        var first = Run(StationDescription(), WinterRegime());
        var second = Run(PipelineNetworkTests.Reversed(StationDescription()), WinterRegime());
        Assert.That(second.Nodes, Is.EqualTo(first.Nodes));
        Assert.That(second.Pipes, Is.EqualTo(first.Pipes));
        Assert.That(second.Sensors, Is.EqualTo(first.Sensors));
    }

    [Test]
    public void StoppedPumpFailsWithNames()
    {
        var error = Assert.Throws<SteadyCalculationException>(() =>
            Run(StationDescription(), WinterRegime().WithPosition(Pump, 0)))!;
        Assert.That(error.Message, Does.Contain($"«{End}»").Or.Contain($"«{Discharge}»"));
        Assert.That(error.InnerException, Is.Not.Null);
    }

    [Test]
    public void ReportsStoppedPumpBetweenGivenPressures()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 1e6)).WithPosition(Pump, 0);
        var description = StationDescription();
        var flat = description.Pipes[0] with { Profile = [new(0, 0), new(100_000, 0)] };
        var result = Run(description with { Pipes = [flat] }, regime);
        var pump = result.Equipment.Single();
        Assert.That((pump.Name, pump.IsClosed), Is.EqualTo((Pump, true)));
        Assert.That(pump.MassFlowRate, Is.Zero);
        Assert.That(pump.PressureChange, Is.EqualTo(1e6 - 701_325).Within(1));
    }

    [Test]
    public void TooHighSummitFailsWithNames()
    {
        var description = StationDescription();
        var high = description.Pipes[0] with { Profile = [new(0, 0), new(60_000, 600), new(100_000, 0)] };
        var error = Assert.Throws<SteadyCalculationException>(() => Run(description with { Pipes = [high] }, WinterRegime()))!;
        Assert.That(error.Message, Does.Contain("«НПС-1 – НПС-2"));
    }

    [Test]
    public void OfftakeFeedingNetworkFails()
    {
        var description = StationDescription() with { Equipment = [new ResistanceDescription("Ф-1", Inlet, Discharge, 1, 1)] };
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6));
        var error = Assert.Throws<SteadyCalculationException>(() => Run(description, regime))!;
        Assert.That(error.Message, Does.Contain($"«{End}»").And.Contain("отбор"));
    }

    [Test]
    public void ReverseFlowThroughRunningPumpFails()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6, new("Лёгкая", 293.15)));
        var error = Assert.Throws<SteadyCalculationException>(() => Run(StationDescription(), regime))!;
        Assert.That(error.Message, Does.Contain($"«{Pump}»").And.Contain("обратн"));
    }

    [Test]
    public void NotesSupplyThatReceivesOil()
    {
        var description = StationDescription() with { Equipment = [new ResistanceDescription("Ф-1", Inlet, Discharge, 1, 1)] };
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6, new("Лёгкая", 293.15)));
        Assert.That(Run(description, regime).Notes, Has.Some.Contains($"«{Inlet}»"));
    }

    [Test]
    public void FindsSummitBetweenGridPoints()
    {
        var pipe = StationDescription().Pipes[0] with
        {
            Profile = [new(0, 0), new(60_000, 150), new(60_200, 200), new(60_400, 150), new(100_000, 0)]
        };
        PipeState Calculate(double step) =>
            Run(StationDescription() with { Pipes = [pipe with { GridStep = step }] }, WinterRegime()).Pipes.Single();
        var (coarse, fine) = (Calculate(500), Calculate(100));
        Assert.That(coarse.MinPressurePosition, Is.EqualTo(60_200).Within(1e-6));
        Assert.That(coarse.MinPressure, Is.EqualTo(fine.MinPressure).Within(100));
    }

    [Test]
    public void TooHighSummitBetweenGridPointsFails()
    {
        var pipe = StationDescription().Pipes[0] with
        {
            Profile = [new(0, 0), new(60_000, 150), new(60_200, 320), new(60_400, 150), new(100_000, 0)]
        };
        var error = Assert.Throws<SteadyCalculationException>(() =>
            Run(StationDescription() with { Pipes = [pipe] }, WinterRegime()))!;
        Assert.That(error.Message, Does.Contain($"«{Pipe}»").And.Contain("60.2"));
    }

    [Test]
    public void ClosedValveCutsOffDeadEnd()
    {
        var description = StationDescription();
        description = description with
        {
            Nodes = [.. description.Nodes, "тупик"],
            Equipment = [.. description.Equipment, new ValveDescription("З-1", End, "тупик", 0.5)]
        };
        try
        {
            Assert.That(Run(description, WinterRegime().WithPosition("З-1", 0)).Nodes, Has.Count.EqualTo(4));
        }
        catch (SteadyCalculationException error)
        {
            Assert.That(error.Message, Does.Contain("«тупик»"));
        }
    }

    [Test]
    public void UnknownRegimeIsArgumentError() =>
        Assert.Throws<ArgumentException>(() => SteadyCalculation.Run(Station(), "летний"));

    [Test]
    public void HonoursCancellation() => Assert.Throws<OperationCanceledException>(() =>
        SteadyCalculation.Run(Station(), Winter, token: new CancellationToken(true)));

    [Test]
    public void NotesMissingHeatExchange() => Assert.That(SteadyCalculation.Run(Station(), Winter).Notes,
        Has.Some.Contains("теплообмен с грунтом не учтён"));

    [Test]
    public void NotesProjectWarnings()
    {
        using var folder = new ProjectFolder(files => files["присадки.yaml"] = "М: {}");
        Assert.That(SteadyCalculation.Run(PipelineProject.Load(folder.Path), Winter).Notes,
            Has.Some.Contains("присадка в расчёте не учтена"));
    }

    private static SteadyResult Run(PipelineDescription description, OperatingRegime regime) =>
        SteadyCalculation.Run(new PipelineProject(description, [regime]), regime.Name);

    private static NodeState Node(SteadyResult result, string name) => result.Nodes.Single(node => node.Name == name);
}
