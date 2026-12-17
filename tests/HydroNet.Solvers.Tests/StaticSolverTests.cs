using HydroNet.Abstractions.Models;
using HydroNet.Network;
using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests;

public class StaticSolverTests
{
    [Test]
    public void IncidenceKeepsGraphOrderAndSelectsOnlyKnownFlowRows()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(40, NodeBorderType.StandardVolumetricFlowRate));
        graph.AddNode(new NodeModel(10, NodeBorderType.Pressure));
        graph.AddNode(new NodeModel(30, NodeBorderType.StandardVolumetricFlowRate));
        graph.AddArc(new ArcModel(8), 10, 40);
        graph.AddArc(new ArcModel(2), 10, 40);
        graph.AddArc(new ArcModel(6), 40, 30);
        graph.AddArc(new ArcModel(1), 30, 30);

        var solver = new HydraulicSolver();
        solver.Initialize(graph);
        var full = solver.GetIncidenceMatrix();
        var reduced = solver.GetIncidenceMatrix(fromFlowRate: true);

        Assert.That(full, Is.InstanceOf<SparseMatrix>());
        Assert.That(full.ToArray(), Is.EqualTo(new double[,]
        {
            {  1,  1, -1, 0 },
            { -1, -1,  0, 0 },
            {  0,  0,  1, 0 }
        }));
        Assert.That(reduced.ToArray(), Is.EqualTo(new double[,]
        {
            { 1, 1, -1, 0 },
            { 0, 0,  1, 0 }
        }));
        Assert.That(solver.GetIncidenceMatrixStart(fromFlowRate: true).ToArray(), Is.EqualTo(new double[,]
        {
            { 0, 0, 1, 0 },
            { 0, 0, 0, 1 }
        }));
        Assert.That(solver.GetIncidenceMatrixEnd(fromFlowRate: true).ToArray(), Is.EqualTo(new double[,]
        {
            { 1, 1, 0, 0 },
            { 0, 0, 1, 1 }
        }));

        var balance = reduced * DenseVector.OfArray([2, 1, 4, 9]);
        Assert.That(balance.ToArray(), Is.EqualTo(new double[] { -1, 4 }));
    }

    [Test]
    public void InitializeCanBeRepeatedForGraphWithOnlyPressureBoundaries()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.StandardVolumetricFlowRate));
        var solver = new HydraulicSolver();
        solver.Initialize(graph);
        Assert.That(solver.GetIncidenceMatrix(true).RowCount, Is.EqualTo(1));
        Assert.That(solver.GetIncidenceMatrix(true).ColumnCount, Is.Zero);

        var pressureGraph = new Graph();
        pressureGraph.AddNode(new NodeModel(2, NodeBorderType.Pressure));
        pressureGraph.AddArc(new ArcModel(3), 2, 2);
        solver.Initialize(pressureGraph);
        Assert.That(solver.GetIncidenceMatrix(true).RowCount, Is.Zero);
        Assert.That(solver.GetIncidenceMatrix(true).ColumnCount, Is.EqualTo(1));
        Assert.That(solver.GetIncidenceMatrix()[0, 0], Is.Zero);
    }

    [Test]
    public void InitializeRejectsMissingModels()
    {
        var graph = new Graph();
        graph.AddNode(1);
        var solver = new HydraulicSolver();
        Assert.That(() => solver.Initialize(graph), Throws.ArgumentException.With.Message.Contains("1"));

        graph.RemoveNode(1);
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure));
        graph.AddArc(17, 2, 2);
        Assert.That(() => solver.Initialize(graph), Throws.ArgumentException.With.Message.Contains("17"));
    }

    private sealed class NodeModel(long id, NodeBorderType borderType) : INodeModel
    {
        public long Id { get; } = id;
        public NodeBorderType BorderType { get; } = borderType;
        public HydraulicFlow Flow { get; } = new(100_000, 0);
        public HydraulicFlow CalcFlow { get; set; }
    }

    private sealed class ArcModel(long id) : IArcModel
    {
        public long Id { get; } = id;
        public HydraulicFlow InletFlow { get; set; }
        public HydraulicFlow OutletFlow { get; set; }
    }
}
