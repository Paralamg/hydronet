using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Tests.Files;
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
        var result = SteadyCalculation.Run(SinglePipe(), "base");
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
        graph.AddArc(new PumpModel(5, [250, 0, -4e-6]), 1, 2); // m3/h, while the description uses m3/s
        graph.AddArc(new PipeModel(6, new PipeGeometry(40_000, 1, 1e-4, 500, [new(0, 0), new(40_000, 100)])), 2, 3);
        graph.AddArc(new PipeModel(7, new PipeGeometry(60_000, 1, 1e-4, 500,
            [new(0, 100), new(20_000, 150), new(60_000, 0)])), 3, 4);
        new StaticSolver(new GraphInitializer(properties), new HydraulicSolver(), new TransportSolver(properties)).Solve(graph);

        foreach (var id in new[] { Inlet, Discharge, Middle, End })
            Assert.That(Node(result, id).Pressure, Is.EqualTo(graph.GetNode(id).Model!.CalcFlow.Pressure).Within(1), $"{id}");
        Assert.That(result.DataPoints.Single().Value + 101_325, Is.EqualTo(Node(result, Middle).Pressure).Within(1e-6));
    }

    [Test]
    public void FilesGiveSameResultAsCode()
    {
        // The example has more profile points and a heat capacity.
        var description = StationDescription().WithProfile(
            new(0, 100), new(20_000, 130), new(40_000, 180), new(60_000, 250), new(80_000, 160), new(100_000, 100));
        description = description with { Oils = [description.Oils[0] with { HeatCapacity = 2000 }] };
        var code = Run(description, WinterRegime());
        var files = SteadyCalculation.Run(PipelineProject.Load(ProjectFolder.ExamplePath), Winter);
        Assert.That(files.Nodes.Select(node => (node.Id, node.Name)), Is.EqualTo(code.Nodes.Select(node => (node.Id, node.Name))));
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
        var description = new PipelineDescription(
            [new(1, NodeType.Supply), new(2, NodeType.Supply), new(3), new(4, NodeType.Offtake)],
            [new(1, 1, 3, 0.5, 0, 1), new(2, 2, 3, 0.5, 0, 1), new(3, 3, 4, 0.5, 0, 1)], [],
            [new(1, [new(0, 0), new(1000, 0)])], [new(1, 850, viscosity, 260), new(2, 900, viscosity, 260)], []);
        var regime = new OperatingRegime("mix", new Dictionary<long, BoundaryCondition>
        {
            [1] = new(BoundaryQuantity.MassFlowRate, 50, new(1, 293.15)),
            [2] = new(BoundaryQuantity.AbsolutePressure, 1e6, new(2, 293.15)),
            [4] = new(BoundaryQuantity.StandardVolumeFlowRate, 0.1)
        }, new Dictionary<long, double>());
        // 50/850 + (m - 50)/900 = 0.1
        Assert.That(-Node(Run(description, regime), 4).ExternalMassFlowRate,
            Is.EqualTo(50 + 900 * (0.1 - 50 / 850.0)).Within(1e-6).Percent);
    }

    [Test]
    public void SupplyByVolumeUsesItsOwnDensity()
    {
        var regime = WinterRegime()
            .With(Inlet, new(BoundaryQuantity.WorkingVolumeFlowRate, Offtake, new(Light, 293.15)))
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
        var description = StationDescription().WithProfile(new(offset, 0), new(offset + 60_000, 150), new(offset + 100_000, 0));
        var pipes = Run(description with
        {
            Pipes = [.. description.Pipes.Select(pipe => pipe with { Start = pipe.Start + offset, End = pipe.End + offset })]
        }, WinterRegime()).Pipes;
        Assert.That(pipes[0].MinPressurePosition, Is.EqualTo(offset + 40_000).Within(1e-6));
        Assert.That(pipes[1].MinPressurePosition, Is.EqualTo(offset + 60_000).Within(1e-6));
        Assert.That(pipes[1].MinPressure, Is.LessThan(pipes[1].OutletPressure).And.LessThan(pipes[1].InletPressure).And.GreaterThan(0));
    }

    [Test]
    public void DataPointsShowAllQuantities()
    {
        DataPointDescription AtNode(long id, DataPointQuantity quantity) =>
            new(id, new DataPointLocation.AtNode(Middle), quantity, 0.01, true);
        DataPointDescription OnArc(long id, long arc, DataPointQuantity quantity) =>
            new(id, new DataPointLocation.OnArc(arc), quantity, 0.01, true);
        var result = Run(StationDescription() with
        {
            DataPoints =
            [
                AtNode(1, DataPointQuantity.GaugePressure), AtNode(2, DataPointQuantity.AbsolutePressure),
                AtNode(3, DataPointQuantity.Temperature), AtNode(4, DataPointQuantity.Density),
                AtNode(5, DataPointQuantity.KinematicViscosity), OnArc(6, Pump, DataPointQuantity.MassFlowRate),
                OnArc(7, SecondPipe, DataPointQuantity.StandardVolumeFlowRate),
                OnArc(8, SecondPipe, DataPointQuantity.WorkingVolumeFlowRate)
            ]
        }, WinterRegime());
        var values = result.DataPoints.ToDictionary(point => point.Id, point => point.Value);
        var (middle, mass) = (Node(result, Middle), -Node(result, End).ExternalMassFlowRate);
        Assert.That(values[1], Is.EqualTo(middle.Pressure - 101_325).Within(1e-6));
        Assert.That(values[2], Is.EqualTo(middle.Pressure));
        Assert.That(values[3], Is.EqualTo(293.15).Within(1e-6));
        Assert.That(values[4], Is.EqualTo(850 * (1 + (middle.Pressure - 101_325) / 1.5e9)).Within(1e-3).Percent);
        Assert.That(values[5], Is.EqualTo(12e-6).Within(0.01).Percent);
        Assert.That(values[6], Is.EqualTo(mass).Within(1e-6));
        Assert.That(values[7], Is.EqualTo(mass / 850).Within(1e-9));
        Assert.That(values[8], Is.EqualTo(mass / values[4]).Within(1e-3).Percent);
    }


    [Test]
    public void DataPointsShowEquipmentPositions()
    {
        var description = StationDescription();
        description = description with
        {
            Equipment = [.. description.Equipment, new ValveDescription(7, Inlet, Discharge, 0.5)],
            DataPoints =
            [
                new DataPointDescription(1, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false),
                new DataPointDescription(2, new DataPointLocation.OnArc(7), DataPointQuantity.Opening, 0, false)
            ]
        };
        Assert.That(Run(description, WinterRegime().WithPosition(Pump, 0.9).WithPosition(7, 0)).DataPoints.Select(point => point.Value),
            Is.EqualTo(new[] { 0.9, 0 }));
        Assert.That(Run(description, WinterRegime().WithPosition(7, 0)).DataPoints[0].Value, Is.EqualTo(1));
    }

    [Test]
    public void FlowAgainstArcIsNegative()
    {
        var description = StationDescription().WithProfile(new(0, 0), new(100_000, 0));
        var reversed = description.Pipes[1] with { From = End, To = Middle };
        var point = new DataPointDescription(2, new DataPointLocation.OnArc(SecondPipe), DataPointQuantity.MassFlowRate, 1, false);
        var result = Run(description with { Pipes = [description.Pipes[0], reversed], DataPoints = [point] }, WinterRegime());
        Assert.That(result.DataPoints[0].Value, Is.EqualTo(Node(result, End).ExternalMassFlowRate).Within(1e-6).And.LessThan(0));
    }

    [Test]
    public void ResultDoesNotDependOnOrder()
    {
        var first = Run(StationDescription(), WinterRegime());
        var second = Run(StationDescription().Reversed(), WinterRegime());
        Assert.That(second.Nodes, Is.EqualTo(first.Nodes));
        Assert.That(second.Pipes, Is.EqualTo(first.Pipes));
        Assert.That(second.DataPoints, Is.EqualTo(first.DataPoints));
    }

    [Test]
    public void StoppedPumpFailsWithNames()
    {
        var error = Assert.Throws<SteadyCalculationException>(() =>
            Run(StationDescription(), WinterRegime().WithPosition(Pump, 0)))!;
        Assert.That(error.Message, Does.Contain("4 «PS2 in»").Or.Contain("2 «PS1 out»"));
        Assert.That(error.InnerException, Is.Not.Null);
    }

    [Test]
    public void ReportsStoppedPumpBetweenGivenPressures()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 1e6)).WithPosition(Pump, 0);
        var pump = Run(StationDescription().WithProfile(new(0, 0), new(100_000, 0)), regime).Equipment.Single();
        Assert.That((pump.Id, pump.Name, pump.IsClosed), Is.EqualTo((Pump, "MNA-1", true)));
        Assert.That(pump.MassFlowRate, Is.Zero);
        Assert.That(pump.PressureChange, Is.EqualTo(1e6 - 701_325).Within(1));
    }

    [Test]
    public void TooHighSummitFailsWithNames()
    {
        var error = Assert.Throws<SteadyCalculationException>(() =>
            Run(StationDescription().WithProfile(new(0, 0), new(60_000, 600), new(100_000, 0)), WinterRegime()))!;
        Assert.That(error.Message, Does.Contain("«"));
    }

    [Test]
    public void OfftakeFeedingNetworkFails()
    {
        var description = StationDescription() with { Equipment = [new ResistanceDescription(Pump, Inlet, Discharge, 1, 1)] };
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6));
        var error = Assert.Throws<SteadyCalculationException>(() => Run(description, regime))!;
        Assert.That(error.Message, Does.Contain("4 «PS2 in»").And.Contain("отбор"));
    }

    [Test]
    public void ReverseFlowThroughRunningPumpFails()
    {
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6, new(Light, 293.15)));
        var error = Assert.Throws<SteadyCalculationException>(() => Run(StationDescription().WithType(End, NodeType.Supply), regime))!;
        Assert.That(error.Message, Does.Contain("101 «MNA-1»").And.Contain("обратн"));
    }

    [Test]
    public void NotesSupplyThatReceivesOil()
    {
        var description = StationDescription() with { Equipment = [new ResistanceDescription(Pump, Inlet, Discharge, 1, 1)] };
        var regime = WinterRegime().With(End, new(BoundaryQuantity.AbsolutePressure, 5e6, new(Light, 293.15)));
        Assert.That(Run(description.WithType(End, NodeType.Supply), regime).Notes, Has.Some.Contains("1 «PS1 in»"));
    }

    [Test]
    public void FindsSummitBetweenGridPoints()
    {
        var description = StationDescription()
            .WithProfile(new(0, 0), new(60_000, 150), new(60_200, 200), new(60_400, 150), new(100_000, 0));
        PipeState Calculate(double step) => Run(description with
        {
            Pipes = [.. description.Pipes.Select(pipe => pipe with { GridStep = step })]
        }, WinterRegime()).Pipes[1];
        var (coarse, fine) = (Calculate(500), Calculate(100));
        Assert.That(coarse.MinPressurePosition, Is.EqualTo(60_200).Within(1e-6));
        Assert.That(coarse.MinPressure, Is.EqualTo(fine.MinPressure).Within(100));
    }

    [Test]
    public void TooHighSummitBetweenGridPointsFails()
    {
        var error = Assert.Throws<SteadyCalculationException>(() => Run(StationDescription()
            .WithProfile(new(0, 0), new(60_000, 150), new(60_200, 320), new(60_400, 150), new(100_000, 0)), WinterRegime()))!;
        Assert.That(error.Message, Does.Contain("103 «KM40-PS2»").And.Contain("60.2"));
    }

    [Test]
    public void ClosedValveCutsOffDeadEnd()
    {
        var description = StationDescription();
        description = description with
        {
            Nodes = [.. description.Nodes, new(5)],
            Equipment = [.. description.Equipment, new ValveDescription(7, End, 5, 0.5)]
        };
        try
        {
            Assert.That(Run(description, WinterRegime().WithPosition(7, 0)).Nodes, Has.Count.EqualTo(5));
        }
        catch (SteadyCalculationException error)
        {
            Assert.That(error.Message, Does.Contain("5"));
        }
    }

    [Test]
    public void UnknownRegimeIsArgumentError() =>
        Assert.Throws<ArgumentException>(() => SteadyCalculation.Run(Station(), "summer"));

    [Test]
    public void ExtremeFlowIsExplainedInRussian()
    {
        // The volume flow is finite, but the mass flow is not.
        var regime = WinterRegime().With(End, new(BoundaryQuantity.WorkingVolumeFlowRate, 1e308));
        var error = Assert.Throws<SteadyCalculationException>(() => Run(StationDescription(), regime))!;
        Assert.That(error.Message, Does.Contain("winter").And.Contain("PS2 in").And.Contain("расход").And.Not.Contain("Parameter"));
    }

    [Test]
    public void HonoursCancellation() => Assert.Throws<OperationCanceledException>(() =>
        SteadyCalculation.Run(Station(), Winter, token: new CancellationToken(true)));

    [Test]
    public void NotesMissingHeatExchange() => Assert.That(SteadyCalculation.Run(Station(), Winter).Notes,
        Has.Some.Contains("теплообмен с грунтом не учтён"));

    [Test]
    public void NotesProjectWarnings()
    {
        using var folder = new ProjectFolder(files => files["additives.json"] = "{}");
        Assert.That(SteadyCalculation.Run(PipelineProject.Load(folder.Path), Winter).Notes,
            Has.Some.Contains("additives.json"));
    }

    [Test]
    public void NotesMissingAdditives() =>
        Assert.That(SteadyCalculation.Run(Station(), Winter).Notes, Has.Some.Contains("присадка не учтена"));

    private static SteadyResult Run(PipelineDescription description, OperatingRegime regime) =>
        SteadyCalculation.Run(new PipelineProject(description, [regime]), regime.Name);

    private static NodeState Node(SteadyResult result, long id) => result.Nodes.Single(node => node.Id == id);
}
