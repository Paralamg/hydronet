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
    public void KeepsIdsOfDescription()
    {
        var graph = PipelineNetwork.Build(Station(), Winter).Graph;
        Assert.That(graph.Nodes.Select(node => node.Id), Is.EqualTo(new[] { Inlet, Discharge, Middle, End }));
        Assert.That(graph.Arcs.Select(arc => (arc.Id, arc.Start.Id, arc.End.Id)), Is.EqualTo(new[]
        {
            (Pump, Inlet, Discharge), (FirstPipe, Discharge, Middle), (SecondPipe, Middle, End)
        }));
    }

    [Test]
    public void PipesSharePartsOfProfile()
    {
        var network = PipelineNetwork.Build(Station(), Winter);
        var (first, second) = (Model<PipeModel>(network, FirstPipe), Model<PipeModel>(network, SecondPipe));
        Assert.That((first.ProfileCoordinates[^1], second.ProfileCoordinates[^1]), Is.EqualTo((40_000, 60_000)));
        Assert.That(first.Heights[^1], Is.EqualTo(100).Within(1e-9)); // 40 of 60 km up to 150 m
        Assert.That(second.Heights[0], Is.EqualTo(100).Within(1e-9));
        Assert.That(second.Heights[^1], Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void PipeWithoutLimitsTakesWholeProfile()
    {
        var description = StationDescription().WithProfile(new(500_000, 10), new(540_000, 20));
        var network = Build(description with
        {
            Pipes = [.. description.Pipes.Select(pipe => pipe with { Start = null, End = null })]
        });
        foreach (var id in new[] { FirstPipe, SecondPipe }) // parallel lines may share the whole profile
            Assert.That(Model<PipeModel>(network, id).ProfileCoordinates[^1], Is.EqualTo(40_000));
    }

    [Test]
    public void CutsPipesFromLongProfileInTheirOwnTime()
    {
        // Every pipe reads its own part only. Counting reads is reliable, unlike measuring time.
        const int pipes = 200, pointsPerPipe = 10;
        var route = new CountingList([.. Enumerable.Range(0, pipes * pointsPerPipe + 1).Select(i => new ElevationPoint(i, i % 7))]);
        for (var i = 0; i < pipes; i++)
        {
            var part = new PipeDescription(1, 1, 2, 1, 0, 1, i * pointsPerPipe + 0.5, (i + 1) * pointsPerPipe - 0.5).Cut(route);
            Assert.That(part, Has.Count.EqualTo(pointsPerPipe + 1));
        }

        Assert.That(route.Reads, Is.LessThan(pipes * 60));
    }

    [Test]
    public void GraphDoesNotDependOnOrder()
    {
        var (first, second) = (Build(StationDescription()).Graph, Build(StationDescription().Reversed()).Graph);
        Assert.That(second.Nodes.Select(node => node.Id), Is.EqualTo(first.Nodes.Select(node => node.Id)));
        Assert.That(second.Arcs.Select(arc => arc.Id), Is.EqualTo(first.Arcs.Select(arc => arc.Id)));
    }

    [Test]
    public void AppliesEquipmentPositions()
    {
        var description = StationDescription() with
        {
            Equipment = [.. StationDescription().Equipment, new ValveDescription(7, Inlet, Discharge, 0.5),
                new ValveDescription(8, Inlet, Discharge, 0.5), new PumpDescription(9, Inlet, Discharge, [250, -1])]
        };
        var network = Build(description, WinterRegime().WithPosition(Pump, 0).WithPosition(7, 0).WithPosition(9, 0.9));
        Assert.That(Model<PumpModel>(network, Pump).IsClosed, Is.True);
        Assert.That(Model<ValveModel>(network, 7).IsClosed, Is.True);
        Assert.That(Model<ValveModel>(network, 8).Opening, Is.EqualTo(1));
        Assert.That(Model<PumpModel>(network, 9).RelativeFrequency, Is.EqualTo(0.9));
    }

    [Test]
    public void CreatesBoundaries()
    {
        var graph = PipelineNetwork.Build(Station(), Winter).Graph;
        var inlet = (ProducerModel)graph.GetNode(Inlet).Model!;
        Assert.That((inlet.Flow.Pressure, inlet.Flow.Temperature), Is.EqualTo((701_325, 293.15)));
        Assert.That(graph.GetNode(Discharge).Model, Is.TypeOf<JunctionModel>());
        var outlet = (ConsumerModel)graph.GetNode(End).Model!;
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
        var error = Assert.Throws<ArgumentException>(() => PipelineNetwork.Build(Station(), "summer"))!;
        Assert.That(error.Message, Does.Contain(Winter).And.Contain("summer"));
    }

    [Test]
    public void FindsRegimeByDecomposedName()
    {
        var project = new PipelineProject(StationDescription(), [WinterRegime() with { Name = "зимний" }]);
        Assert.That(PipelineNetwork.Build(project, "зимний".Normalize(NormalizationForm.FormD)).Graph.Nodes, Is.Not.Empty);
    }

    [TestCase("У дуги 101 нельзя обратить производную.", "У дуги 101 «MNA-1» нельзя обратить производную.")]
    [TestCase("В компоненте (узлы 2, 3, 4) нет давления.", "В компоненте (узлы 2 «PS1 out», 3, 4 «PS2 in») нет давления.")]
    [TestCase("узлы 2, 3 и ещё 4", "узлы 2 «PS1 out», 3 и ещё 4")]
    [TestCase("Лимит итераций: 101. Узел 1 не найден за 2 прохода.", "Лимит итераций: 101. Узел 1 «PS1 in» не найден за 2 прохода.")]
    [TestCase("Поправка дала 4.5 Па в точке 2 дуги 102.", "Поправка дала 4.5 Па в точке 2 дуги 102 «PS1-KM40».")]
    [TestCase("Переключаются клапаны: 101, 103.", "Переключаются клапаны: 101 «MNA-1», 103 «KM40-PS2».")]
    [TestCase("Насос 101 остановлен.", "Насос 101 «MNA-1» остановлен.")]
    public void AddsNamesToSolverMessages(string message, string expected) =>
        Assert.That(PipelineNetwork.Build(Station(), Winter).AddNames(message), Is.EqualTo(expected));

    private static PipelineNetwork Build(PipelineDescription description, OperatingRegime? regime = null) =>
        PipelineNetwork.Build(new PipelineProject(description, [regime ?? WinterRegime()]), Winter);

    private static T Model<T>(PipelineNetwork network, long id) => (T)network.Graph.GetArc(id).Model!;

    private sealed class CountingList(ElevationPoint[] points) : IReadOnlyList<ElevationPoint>
    {
        public int Reads { get; private set; }

        public int Count => points.Length;

        public ElevationPoint this[int index]
        {
            get
            {
                Reads++;
                return points[index];
            }
        }

        public IEnumerator<ElevationPoint> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
