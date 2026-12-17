using NUnit.Framework;

namespace HydroNet.Network.Tests;

[TestFixture]
public class GraphExtensionsTests
{
    [Test]
    public void BuildIncidenceMatrixUsesInsertionOrderAndArcDirection()
    {
        var graph = new Graph();
        graph.AddNode(40);
        graph.AddNode(20);
        graph.AddNode(30);
        graph.AddNode(10);
        graph.AddArc(90, 30, 40);
        graph.AddArc(20, 40, 20);
        graph.AddArc(50, 30, 40);
        graph.AddArc(10, 20, 20);
        graph.AddArc(30, 20, 30);

        var matrix = graph.BuildIncidenceMatrix();

        var expected = new[,]
        {
            {  1, -1,  1, 0,  0 },
            {  0,  1,  0, 0, -1 },
            { -1,  0, -1, 0,  1 },
            {  0,  0,  0, 0,  0 }
        };
        Assert.That(matrix.GetLength(0), Is.EqualTo(expected.GetLength(0)));
        Assert.That(matrix.GetLength(1), Is.EqualTo(expected.GetLength(1)));
        Assert.That(matrix, Is.EqualTo(expected));
    }

    [TestCase(0)]
    [TestCase(2)]
    public void BuildIncidenceMatrixWithoutArcsKeepsOneRowPerNode(int nodeCount)
    {
        var graph = new Graph();
        for (int id = 0; id < nodeCount; id++)
            graph.AddNode(id);

        var matrix = graph.BuildIncidenceMatrix();

        Assert.That(matrix.GetLength(0), Is.EqualTo(nodeCount));
        Assert.That(matrix.GetLength(1), Is.Zero);
    }

    [Test]
    public void BuildIncidenceMatrixRejectsNullGraph()
    {
        Assert.That(
            () => GraphExtensions.BuildIncidenceMatrix(null!),
            Throws.ArgumentNullException.With.Property(nameof(ArgumentNullException.ParamName)).EqualTo("graph"));
    }
}
