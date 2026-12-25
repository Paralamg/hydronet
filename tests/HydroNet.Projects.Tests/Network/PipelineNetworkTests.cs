using System.Text;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Network;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Projects.Tests.Network;

public class PipelineNetworkTests
{
    [Test]
    public void SplitsPipeAtSensor()
    {
        var network = PipelineNetwork.Build(Station(), Winter);
        var sections = Sections(network);
        Assert.That(sections, Has.Length.EqualTo(2));
        Assert.That(network.Graph.GetArc(sections[0].Id).End.Id, Is.EqualTo(network.SensorNodeIds["PT-1"]));
        Assert.That(network.Graph.GetArc(sections[1].Id).Start.Id, Is.EqualTo(network.SensorNodeIds["PT-1"]));
        Assert.That(sections.Sum(pipe => pipe.ProfileCoordinates[^1]), Is.EqualTo(100_000).Within(1e-6));
        Assert.That(sections[0].Heights[^1], Is.EqualTo(100).Within(1e-9)); // 40 of 60 km up to 150 m
        Assert.That(sections[1].Heights[0], Is.EqualTo(100).Within(1e-9));
    }

    [Test]
    public void KeepsRoutePositionsOfPipeWithOffset()
    {
        var description = StationDescription();
        var pipe = description.Pipes[0];
        var shifted = pipe with { Profile = [.. pipe.Profile.Select(p => new ElevationPoint(p.Coordinate + 500_000, p.Height))] };
        var network = Build(description with { Pipes = [shifted], Sensors = [At("PT-1", 540_000)] });
        Assert.That(Sections(network).Select(section => section.Coordinates[^1]),
            Is.EqualTo(new double[] { 40_000, 60_000 }).Within(1e-6));
    }

    [TestCase(0, Discharge)]
    [TestCase(0.5, Discharge)]
    [TestCase(99_999.5, End)]
    [TestCase(100_000, End)]
    public void SensorAtPipeEndUsesNode(double position, string node)
    {
        var network = Build(StationDescription() with { Sensors = [At("PT-1", position)] });
        Assert.That(Sections(network), Has.Length.EqualTo(1));
        Assert.That(network.SensorNodeIds["PT-1"], Is.EqualTo(network.NodeIds[node]));
    }

    [TestCase(40_000)]
    [TestCase(40_000.4)]
    public void SensorsAtSamePositionShareNode(double second)
    {
        var network = Build(StationDescription() with { Sensors = [At("PT-1", 40_000), At("PT-2", second)] });
        Assert.That(Sections(network), Has.Length.EqualTo(2));
        Assert.That(network.SensorNodeIds["PT-1"], Is.EqualTo(network.SensorNodeIds["PT-2"]));
    }

    [Test]
    public void SensorAtNodeUsesIt()
    {
        var sensor = At("FT-1", 0) with { Location = new SensorLocation.AtNode(Discharge) };
        var network = Build(StationDescription() with { Sensors = [sensor] });
        Assert.That(network.SensorNodeIds["FT-1"], Is.EqualTo(network.NodeIds[Discharge]));
    }

    [Test]
    public void IdsDoNotDependOnOrder()
    {
        var description = StationDescription() with
        {
            Nodes = [Inlet, Discharge, End, "НПС-3"],
            Pipes = [StationDescription().Pipes[0],
                new PipeDescription("вторая", End, "НПС-3", 1, 0, [new(0, 0), new(1000, 0)])],
            Sensors = [At("PT-1", 40_000), At("PT-2", 70_000)]
        };
        var first = Build(description);
        var second = Build(Reversed(description));
        Assert.That(second.NodeIds, Is.EquivalentTo(first.NodeIds));
        Assert.That(second.SensorNodeIds, Is.EquivalentTo(first.SensorNodeIds));
        Assert.That(second.ArcIds.Keys, Is.EquivalentTo(first.ArcIds.Keys));
        foreach (var (name, ids) in first.ArcIds)
            Assert.That(second.ArcIds[name], Is.EqualTo(ids));
        Assert.That(second.Graph.Nodes.Select(node => node.Id), Is.EqualTo(first.Graph.Nodes.Select(node => node.Id)));
        Assert.That(second.Graph.Arcs.Select(arc => (arc.Id, arc.Start.Id, arc.End.Id)),
            Is.EqualTo(first.Graph.Arcs.Select(arc => (arc.Id, arc.Start.Id, arc.End.Id))));
    }

    [Test]
    public void IdsAreUniqueAcrossNodesAndArcs()
    {
        var graph = PipelineNetwork.Build(Station(), Winter).Graph;
        var ids = graph.Nodes.Select(node => node.Id).Concat(graph.Arcs.Select(arc => arc.Id)).ToArray();
        Assert.That(ids, Is.Unique);
        Assert.That(ids.Min(), Is.EqualTo(100_001));
        Assert.That(ids.Max(), Is.EqualTo(100_000 + ids.Length));
    }

    [Test]
    public void NamesObjectsById()
    {
        var network = PipelineNetwork.Build(Station(), Winter);
        Assert.That(network.NameOf(network.NodeIds[End]), Is.EqualTo(End));
        Assert.That(network.ArcIds[Pipe].Select(network.NameOf), Is.All.EqualTo(Pipe));
        Assert.That(network.NameOf(network.ArcIds[Pump].Single()), Is.EqualTo(Pump));
        Assert.That(network.NameOf(network.SensorNodeIds["PT-1"]), Is.EqualTo("НПС-1 – НПС-2, 40 км"));
        Assert.That(network.NameOf(1), Is.Null);
    }

    [Test]
    public void AppliesEquipmentPositions()
    {
        var description = StationDescription() with
        {
            Equipment = [.. StationDescription().Equipment, new ValveDescription("З-1", Inlet, Discharge, 0.5),
                new ValveDescription("З-2", Inlet, Discharge, 0.5), new PumpDescription("МНА-2", Inlet, Discharge, [250, -1])]
        };
        var network = Build(description, WinterRegime().WithPosition(Pump, 0).WithPosition("З-1", 0).WithPosition("МНА-2", 0.9));
        Assert.That(((PumpModel)Model(network, Pump)).IsClosed, Is.True);
        Assert.That(((ValveModel)Model(network, "З-1")).IsClosed, Is.True);
        Assert.That(((ValveModel)Model(network, "З-2")).Opening, Is.EqualTo(1));
        Assert.That(((PumpModel)Model(network, "МНА-2")).RelativeFrequency, Is.EqualTo(0.9));
    }

    [Test]
    public void CreatesBoundaries()
    {
        var network = PipelineNetwork.Build(Station(), Winter);
        var inlet = (ProducerModel)network.Graph.GetNode(network.NodeIds[Inlet]).Model!;
        Assert.That((inlet.Flow.Pressure, inlet.Flow.Temperature), Is.EqualTo((701_325, 293.15)));
        Assert.That(network.Graph.GetNode(network.NodeIds[Discharge]).Model, Is.TypeOf<JunctionModel>());
        var outlet = (ConsumerModel)network.Graph.GetNode(network.NodeIds[End]).Model!;
        Assert.That(outlet.Flow.MassFlowRate, Is.EqualTo(-850 * 2500 / 3600.0).Within(1e-9)); // standard density
    }

    [Test]
    public void BuildsIndependentGraphs()
    {
        var project = Station();
        var (first, second) = (PipelineNetwork.Build(project, Winter), PipelineNetwork.Build(project, Winter));
        Assert.That(first.Graph.Nodes.Select(node => node.Model), Has.None.AnyOf(second.Graph.Nodes.Select(node => node.Model).ToArray()));
        Assert.That(first.Graph.Arcs.Select(arc => arc.Model), Has.None.AnyOf(second.Graph.Arcs.Select(arc => arc.Model).ToArray()));
    }

    [Test]
    public void UnknownRegimeNamesAvailable()
    {
        var error = Assert.Throws<ArgumentException>(() => PipelineNetwork.Build(Station(), "летний"))!;
        Assert.That(error.Message, Does.Contain(Winter).And.Contain("летний"));
    }

    [Test]
    public void FindsRegimeByDecomposedName() =>
        Assert.That(PipelineNetwork.Build(Station(), Winter.Normalize(NormalizationForm.FormD)).Graph.Nodes, Is.Not.Empty);

    internal static PipelineDescription Reversed(PipelineDescription description) => description with
    {
        Nodes = [.. description.Nodes.Reverse()], Pipes = [.. description.Pipes.Reverse()],
        Equipment = [.. description.Equipment.Reverse()], Oils = [.. description.Oils.Reverse()],
        Sensors = [.. description.Sensors.Reverse()]
    };

    private static SensorDescription At(string tag, double position) =>
        new(tag, new SensorLocation.OnPipe(Pipe, position), SensorQuantity.GaugePressure, "МПа", 15_000, false);

    private static PipelineNetwork Build(PipelineDescription description, OperatingRegime? regime = null) =>
        PipelineNetwork.Build(new PipelineProject(description, [regime ?? WinterRegime()]), Winter);

    private static PipeModel[] Sections(PipelineNetwork network) =>
        [.. network.ArcIds[Pipe].Select(id => (PipeModel)network.Graph.GetArc(id).Model!)];

    private static ArcModel Model(PipelineNetwork network, string name) =>
        (ArcModel)network.Graph.GetArc(network.ArcIds[name].Single()).Model!;
}
