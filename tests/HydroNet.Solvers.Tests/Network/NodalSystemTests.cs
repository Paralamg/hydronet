using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Network;

/// <summary>Direct CSR assembly of the nodal system J·δp = −r from two-port linearizations.</summary>
public class NodalSystemTests
{
    /// <summary>
    /// Free nodes 40 and 30, fixed node 10; arcs 10→40 twice, 40→30 and a loop at 30. The fixed node has no column,
    /// the arcs from it touch only the diagonal of 40, the loop adds an exact zero.
    /// </summary>
    [Test]
    public void PatternKeepsOnlyFreeNodesAndStampsSignedBlocks()
    {
        var solver = Initialize(out _);
        var system = solver.System!;
        Assert.That(system.RowCount, Is.EqualTo(2));
        Assert.That(system.NonZeroCount, Is.EqualTo(4));

        // Arcs with one law: equal predicted flows and equal derivative rows at both ends.
        var flows = new[] { 2.0, 1, 4, 9 };
        var start = new[] { 0.5, 0.25, 0.125, 3 };
        var end = new[] { -0.5, -0.25, -0.0625, -3 };
        system.Reset([0.75, -0.5]);
        for (var i = 0; i < 4; i++)
            system.Stamp(i, new PortLinearization(flows[i], flows[i], start[i], end[i], start[i], end[i], 0));

        // r = q + Σ(entering) ĝ − Σ(leaving) ĝ: node 40 receives arcs 8 and 2 and feeds arc 6.
        Assert.That(system.Residual.ToArray(), Is.EqualTo(new[] { 0.75 + 2 + 1 - 4, -0.5 + 4 }));
        // J = ∂r/∂p: the start row takes −Y of the inlet flow, the end row +Y of the outlet flow.
        Assert.That(system[0, 0], Is.EqualTo(-0.5 - 0.25 - 0.125));
        Assert.That(system[0, 1], Is.EqualTo(0.0625));
        Assert.That(system[1, 0], Is.EqualTo(0.125));
        Assert.That(system[1, 1], Is.EqualTo(-0.0625));

        // Magnitudes sum |contribution| per entry; the loop's exact zero adds nothing.
        Assert.That(system.Magnitudes, Is.EquivalentTo(new[] { 0.5 + 0.25 + 0.125, 0.0625, 0.125, 0.0625 }));
    }

    /// <summary>A two-port with decoupled ends (method of characteristics) adds no off-diagonal entries.</summary>
    [Test]
    public void DecoupledTwoPortHasNoCrossEntries()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.MassFlowRate));
        graph.AddNode(new NodeModel(2, NodeBorderType.MassFlowRate));
        graph.AddNode(new NodeModel(3, NodeBorderType.Pressure));
        graph.AddArc(new ArcModel(5), 2, 3);
        var network = ComputationalNetwork.BuildSteady(graph);
        network.AddBranch(new TwoPortBranch(0, 1, 7, new Decoupled()), 0, 0);
        var solver = new HydraulicSolver();
        solver.Initialize(network);

        var system = solver.System!;
        Assert.That(system.NonZeroCount, Is.EqualTo(2), "only the diagonal");
        system.Reset([0, 0]);
        system.Stamp(0, new PortLinearization(0, 0, 0, 0, 0, 0, 0));
        system.Stamp(1, new PortLinearization(3, 5, 0.5, 0, 0, -0.25, 0));
        Assert.That(system.Residual.ToArray(), Is.EqualTo(new[] { -3.0, 5 }));
        Assert.That(system[0, 0], Is.EqualTo(-0.5));
        Assert.That(system[1, 1], Is.EqualTo(-0.25));
    }

    /// <summary>
    /// Integration plan, "Протокол численной сверки", item 1: chain 0→1→2, p = (110, 100, 90) Pa, fixed ends,
    /// s₁ = 0, m = (2, 1) kg/s, laws F = pᵢ − pⱼ − R·m with R = (2, 4) Pa·s/kg. Reference K = −3/4, b = −5/2,
    /// Δp₁ = 10/3 Pa and both new flows 10/3 kg/s.
    /// </summary>
    [Test]
    public void ProtocolChainMatchesRationalReference()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(0, NodeBorderType.Pressure));
        graph.AddNode(new NodeModel(1, NodeBorderType.MassFlowRate));
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure));
        graph.AddArc(new ArcModel(10), 0, 1);
        graph.AddArc(new ArcModel(11), 1, 2);
        var solver = new HydraulicSolver();
        solver.Initialize(ComputationalNetwork.BuildSteady(graph));
        var system = solver.System!;

        var first = HydraulicSolver.LinearizeLaw(2, new ArcParameters(110 - 100 - 2 * 2, 1, -1, -2), -1.0 / 2);
        var second = HydraulicSolver.LinearizeLaw(1, new ArcParameters(100 - 90 - 4 * 1, 1, -1, -4), -1.0 / 4);
        system.Reset([0]);
        system.Stamp(0, first);
        system.Stamp(1, second);

        Assert.That(system[0, 0], Is.EqualTo(-0.75));
        Assert.That(-system.Residual[0], Is.EqualTo(-2.5), "b = −r");
        var dp = -system.Residual[0] / system[0, 0];
        Assert.That(dp, Is.EqualTo(10.0 / 3).Within(1e-15));
        Assert.That(first.OutletFlow + first.OutletByOutlet * dp, Is.EqualTo(10.0 / 3).Within(1e-15));
        Assert.That(second.InletFlow + second.InletByInlet * dp, Is.EqualTo(10.0 / 3).Within(1e-15));
    }

    [Test]
    public void InitializeCanBeRepeatedForGraphWithOnlyPressureBoundaries()
    {
        var graph = new Graph();
        graph.AddNode(new NodeModel(1, NodeBorderType.MassFlowRate));
        var solver = new HydraulicSolver();
        solver.Initialize(ComputationalNetwork.BuildSteady(graph));
        Assert.That(solver.System!.RowCount, Is.EqualTo(1));
        Assert.That(solver.System.NonZeroCount, Is.EqualTo(1));

        var pressureGraph = new Graph();
        pressureGraph.AddNode(new NodeModel(2, NodeBorderType.Pressure));
        pressureGraph.AddArc(new ArcModel(3), 2, 2);
        solver.Initialize(ComputationalNetwork.BuildSteady(pressureGraph));
        Assert.That(solver.System!.RowCount, Is.Zero);
        Assert.That(solver.System.NonZeroCount, Is.Zero);
    }

    [Test]
    public void InitializeRejectsMissingModels()
    {
        var graph = new Graph();
        graph.AddNode(1);
        var solver = new HydraulicSolver();
        Assert.That(() => solver.Initialize(ComputationalNetwork.BuildSteady(graph)), Throws.ArgumentException.With.Message.Contains("1"));

        graph.RemoveNode(1);
        graph.AddNode(new NodeModel(2, NodeBorderType.Pressure));
        graph.AddArc(17, 2, 2);
        Assert.That(() => solver.Initialize(ComputationalNetwork.BuildSteady(graph)), Throws.ArgumentException.With.Message.Contains("17"));
    }

    private static HydraulicSolver Initialize(out Graph graph)
    {
        graph = new Graph();
        graph.AddNode(new NodeModel(40, NodeBorderType.MassFlowRate));
        graph.AddNode(new NodeModel(10, NodeBorderType.Pressure));
        graph.AddNode(new NodeModel(30, NodeBorderType.MassFlowRate));
        graph.AddArc(new ArcModel(8), 10, 40);
        graph.AddArc(new ArcModel(2), 10, 40);
        graph.AddArc(new ArcModel(6), 40, 30);
        graph.AddArc(new ArcModel(1), 30, 30);
        var solver = new HydraulicSolver();
        solver.Initialize(ComputationalNetwork.BuildSteady(graph));
        return solver;
    }

    private sealed class NodeModel(long id, NodeBorderType borderType) : INodeModel
    {
        public long Id { get; } = id;
        public bool IsProducer => false;
        public NodeBorderType BorderType { get; } = borderType;
        public Flow Flow { get; } = new(100_000, 0);
        public Flow CalcFlow { get; set; }
    }

    private sealed class ArcModel(long id) : IArcModel, IHydraulicSolver
    {
        public ArcParameters SolveHydraulic() => default;
        public long Id { get; } = id;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }
    }

    private sealed class Decoupled : ITwoPortArc
    {
        public bool HasDecoupledEnds => true;
        public void BeginStep(double timeStep) { }
        public PortLinearization Linearize(double inletPressure, double outletPressure) => default;
        public void Correct(double inletPressureCorrection, double outletPressureCorrection) { }
        public void CompleteStep() { }
    }
}
