using HydroNet.Calibration.Archive;
using HydroNet.Projects.Description;
using NUnit.Framework;
using static HydroNet.Projects.Tests.TestProjects;

namespace HydroNet.Calibration.Tests.Archive;

public class PointNeighborsTests
{
    // Inlet (1) -pump 101- Discharge (2) -pipe 102- Middle (3) -pipe 103- End (4)
    private static readonly PipelineDescription Line = StationDescription();

    [Test]
    public void NearestPointsAlongLine() =>
        AssertNeighbors(Line, [Pressure(1, Discharge), Pressure(2, Middle), Pressure(3, End)], (1, [2]), (2, [1, 3]), (3, [2]));

    [Test]
    public void SkipsNodesWithoutPoints() =>
        AssertNeighbors(Line, [Pressure(1, Inlet), Pressure(2, End)], (1, [2]), (2, [1]));

    [Test]
    public void FlowIsNeighborOfPressure() =>
        AssertNeighbors(Line, [Pressure(1, Discharge), Flow(2, FirstPipe), Pressure(3, Middle)], (1, [2]), (2, [1, 3]), (3, [2]));

    [Test]
    public void PointsOfOneNodeSeeEachOtherAndFurther() =>
        AssertNeighbors(Line, [Pressure(1, Middle), Pressure(2, Middle), Pressure(3, End)], (1, [2, 3]), (2, [1, 3]), (3, [1, 2]));

    [Test]
    public void OtherQuantitiesAreSkipped() =>
        AssertNeighbors(Line,
        [
            Pressure(1, Inlet), Pressure(3, End), Pressure(4, Middle) with { Quantity = DataPointQuantity.Temperature },
            new(5, new DataPointLocation.OnArc(Pump), DataPointQuantity.Frequency, 0, false)
        ], (1, [3]), (3, [1]), (4, [1, 3]));

    [Test]
    public void HandlesRingsAndParallelArcs()
    {
        var ring = Line with
        {
            Pipes = [.. Line.Pipes, Line.Pipes[1] with { Id = 104 }, Line.Pipes[1] with { Id = 105, From = End, To = Discharge }]
        };
        AssertNeighbors(ring, [Pressure(1, Middle), Pressure(2, End)], (1, [2]), (2, [1]));
        AssertNeighbors(ring, [Pressure(1, Middle)], (1, []));
    }

    private static void AssertNeighbors(PipelineDescription network, DataPointDescription[] points, params (long Point, long[] Neighbors)[] expected)
    {
        var found = PointNeighbors.Find(network with { DataPoints = points });
        foreach (var (point, neighbors) in expected)
            Assert.That(found[point], Is.EqualTo(neighbors), $"{point}");
    }

    private static DataPointDescription Pressure(long id, long node) =>
        new(id, new DataPointLocation.AtNode(node), DataPointQuantity.GaugePressure, 15_000, false);

    private static DataPointDescription Flow(long id, long arc) =>
        new(id, new DataPointLocation.OnArc(arc), DataPointQuantity.MassFlowRate, 1, false);
}
