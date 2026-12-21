using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class HydraulicSolverIterationTests
{
    [Test]
    public void RoundingAtFixedPressuresDoesNotRequireAnInverseFlowDerivative()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.Pressure, new(100_000, 0)));
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure, new(7_000, 0)));
        // 0,07 · 100000 − 7000 даёт остаток порядка 10⁻¹² Па.
        var stationary = new ArcModel(3, 0, 0.07, -1, 0);
        var active = new ArcModel(4, 0, 1, -1, 2);
        graph.AddArc(stationary, 1, 2);
        graph.AddArc(active, 1, 2);

        new HydraulicSolver().Solve(graph);

        Assert.That(stationary.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(active.InletFlow.MassFlowRate, Is.EqualTo(46_500));
    }

    [Test]
    public void OneMggIterationMatchesFullNewtonSystem()
    {
        var graph = new Graph();
        var first = new NodeModel(40, NodeBorderType.Pressure, new(110, 0));
        var second = new NodeModel(7, NodeBorderType.MassFlowRate, new(100, 1));
        var third = new NodeModel(91, NodeBorderType.MassFlowRate, new(90, -1));
        var fourth = new NodeModel(12, NodeBorderType.Pressure, new(80, 0));
        foreach (var node in new[] { first, second, third, fourth })
            graph.AddNode(node);

        var firstArc = new ArcModel(5, 2, 1, -1, 2);
        var secondArc = new ArcModel(9, 1, 2, -3, 4);
        var thirdArc = new ArcModel(3, 3, 1, -1, 2);
        var fourthArc = new ArcModel(2, 4, 1, -1, 2);
        graph.AddArc(firstArc, first.Id, second.Id);
        graph.AddArc(secondArc, second.Id, third.Id);
        graph.AddArc(thirdArc, third.Id, fourth.Id);
        graph.AddArc(fourthArc, second.Id, fourth.Id);

        // Поправки идут в порядке Δp₂, Δp₃, ΔG₁, ΔG₂, ΔG₃, ΔG₄.
        var jacobian = DenseMatrix.OfArray(new double[,]
        {
            {  0,  0,  1, -1,  0, -1 },
            {  0,  0,  0,  1, -1,  0 },
            { -1,  0, -2,  0,  0,  0 },
            {  2, -3,  0, -4,  0,  0 },
            {  0,  1,  0,  0, -2,  0 },
            {  1,  0,  0,  0,  0, -2 }
        });
        var newtonCorrection = jacobian.Svd().Solve(DenseVector.OfArray([2, 3, -6, 74, -4, -12]));

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 1 });

        var pressureCorrection = new[] { second.CalcFlow.Pressure - 100, third.CalcFlow.Pressure - 90 };
        var flowCorrection = new[]
        {
            firstArc.InletFlow.MassFlowRate - 2,
            secondArc.InletFlow.MassFlowRate - 1,
            thirdArc.InletFlow.MassFlowRate - 3,
            fourthArc.InletFlow.MassFlowRate - 4
        };
        Assert.That(pressureCorrection.Concat(flowCorrection), Is.EqualTo(newtonCorrection.ToArray()).Within(1e-12));
        Assert.That(first.CalcFlow.Pressure, Is.EqualTo(110));
        Assert.That(fourth.CalcFlow.Pressure, Is.EqualTo(80));
        Assert.That(first.CalcFlow.MassFlowRate, Is.EqualTo(firstArc.InletFlow.MassFlowRate));
        Assert.That(second.CalcFlow.MassFlowRate, Is.EqualTo(1));
        Assert.That(third.CalcFlow.MassFlowRate, Is.EqualTo(-1));
        Assert.That(secondArc.OutletFlow.Pressure, Is.EqualTo(third.CalcFlow.Pressure));
        Assert.That(secondArc.OutletFlow.MassFlowRate, Is.EqualTo(secondArc.InletFlow.MassFlowRate));
    }

    [Test]
    public void FixedPressuresAllowReverseFlowWithoutPressureUnknowns()
    {
        var graph = new Graph();
        var first = new NodeModel(1, NodeBorderType.Pressure, new(100, 0));
        var second = new NodeModel(2, NodeBorderType.Pressure, new(110, 0));
        var arc = new ArcModel(3, 0, 1, -1, 2);
        graph.AddNode(first);
        graph.AddNode(second);
        graph.AddArc(arc, 1, 2);

        new HydraulicSolver().Solve(graph);

        Assert.That(arc.InletFlow, Is.EqualTo(new Flow(100, -5)));
        Assert.That(arc.OutletFlow, Is.EqualTo(new Flow(110, -5)));
        Assert.That(first.CalcFlow.MassFlowRate, Is.EqualTo(-5));
        Assert.That(second.CalcFlow.MassFlowRate, Is.EqualTo(5));
    }

    [Test]
    public void FailedIterationLeavesPreviousConditionsIntact()
    {
        var graph = new Graph();
        var first = new NodeModel(1, NodeBorderType.Pressure, new(110, 0));
        var second = new NodeModel(2, NodeBorderType.Pressure, new(100, 0));
        var arc = new ArcModel(3, 0, 1, -1, 0);
        graph.AddNode(first);
        graph.AddNode(second);
        graph.AddArc(arc, 1, 2);
        first.CalcFlow = new(115, 3);
        arc.InletFlow = new(115, 3);
        arc.OutletFlow = new(103, 2);

        Assert.That(() => new HydraulicSolver().Solve(graph),
            Throws.InvalidOperationException.With.Message.Contains("3"));
        Assert.That(first.CalcFlow, Is.EqualTo(new Flow(115, 3)));
        Assert.That(arc.InletFlow, Is.EqualTo(new Flow(115, 3)));
        Assert.That(arc.OutletFlow, Is.EqualTo(new Flow(103, 2)));
    }

    [Test]
    public void NonlinearArcRequiresResidualCheckAfterCorrection()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.Pressure, new(106, 0)));
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure, new(100, 0)));
        var arc = new NonlinearArcModel();
        graph.AddArc(arc, 1, 2);
        var solver = new HydraulicSolver();

        Assert.That(() => solver.Solve(graph, new HydraulicOptions { MaxIterations = 1 }),
            Throws.InvalidOperationException.With.Message.Contains("Лимит итераций: 1."));
        Assert.That(arc.InletFlow, Is.EqualTo(default(Flow)));
        Assert.That(arc.OutletFlow, Is.EqualTo(default(Flow)));

        solver.Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-10 });

        Assert.That(arc.InletFlow.MassFlowRate, Is.EqualTo(2).Within(1e-10));
        Assert.That(arc.OutletFlow.MassFlowRate, Is.EqualTo(2).Within(1e-10));
    }

    [Test]
    public void SolvedQuadraticArcBetweenFixedPressuresNeedsNoCorrection()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.Pressure, new(100, 0)));
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure, new(100, 0)));
        graph.AddNode(new NodeModel(4, NodeBorderType.Pressure, new(90, 0)));
        var stationary = new NonlinearArcModel(linearResistance: 0);
        var active = new ArcModel(5, 0, 1, -1, 2);
        graph.AddArc(stationary, 1, 2);
        graph.AddArc(active, 2, 4);

        new HydraulicSolver().Solve(graph);

        Assert.That(stationary.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(active.InletFlow.MassFlowRate, Is.EqualTo(5));
    }

    private sealed class NonlinearArcModel(double linearResistance = 1) : IArcModel, IHydraulicSolver
    {
        public long Id => 3;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }

        public ArcParameters SolveHydraulic()
        {
            var flowRate = InletFlow.MassFlowRate;
            var factor = InletFlow.Pressure - OutletFlow.Pressure - linearResistance * flowRate - flowRate * Math.Abs(flowRate);
            return new(factor, 1, -1, -linearResistance - 2 * Math.Abs(flowRate));
        }
    }

    private sealed class NodeModel(long id, NodeBorderType borderType, Flow flow) : INodeModel
    {
        public long Id { get; } = id;
        public bool IsProducer => false;
        public NodeBorderType BorderType { get; } = borderType;
        public Flow Flow { get; } = flow;
        public Flow CalcFlow { get; set; } = flow;
    }

    private sealed class ArcModel(long id, double flow, double inletSlope, double outletSlope, double resistance)
        : IArcModel, IHydraulicSolver
    {
        public long Id { get; } = id;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public Flow InletFlow { get; set; } = new(0, flow);
        public Flow OutletFlow { get; set; } = new(0, flow);

        public ArcParameters SolveHydraulic()
        {
            var factor = inletSlope * InletFlow.Pressure + outletSlope * OutletFlow.Pressure
                         - resistance * InletFlow.MassFlowRate;

            return new(factor, inletSlope, outletSlope, -resistance);
        }
    }
}
