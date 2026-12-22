using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class DeadEndEliminationTests
{
    private const double Gravity = 9.81;

    // The minimal repro of the scaling bench: a line of 30 km pipes with one open pendant valve per section that ends in a
    // closed valve back to the line. Before the elimination the zero-flow secant of the pendant valves made the matrix
    // numerically singular.
    [Test]
    public void SteadyLineWithPendantValvesConverges()
    {
        const int sections = 50;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var pendants = new List<(long Parent, long Node, ValveModel Valve, ValveModel Closed)>();
        for (var i = 1; i <= sections; i++)
        {
            var node = 100L + i;
            graph.AddNode(i == sections ? ConsumerModel.FromMassFlowRate(node, 30) : new JunctionModel(node));
            graph.AddArc(new PipeModel(1000 + i, Horizontal(30_000, 1000), PipeMode.QuasiSteady, Wall),
                i == 1 ? 1 : node - 1, node);
            var pendant = 200L + i;
            graph.AddNode(new JunctionModel(pendant));
            var valve = new ValveModel(2000 + i, Diameter, 2);
            var closed = new ValveModel(3000 + i, Diameter, 2) { IsClosed = true };
            graph.AddArc(valve, node, pendant);
            graph.AddArc(closed, pendant, node);
            pendants.Add((node, pendant, valve, closed));
        }

        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Tight);

        Assert.Multiple(() =>
        {
            foreach (var (parent, node, valve, closed) in pendants)
            {
                Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
                Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);
                Assert.That(closed.InletFlow.MassFlowRate, Is.Zero);
                Assert.That(Pressure(graph, node), Is.EqualTo(Pressure(graph, parent)).Within(Tight.PressureAccuracy));
                Assert.That(valve.OutletFlow.Pressure, Is.EqualTo(Pressure(graph, node)));
            }

            Assert.That(solver.Diagnostics.PeeledNodes, Is.EqualTo(sections));
            Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
        });
    }

    // A standby pump ending in a closed valve: zero flow, its discharge holds the shut-off head ρ g s² H(0).
    [Test]
    public void SteadyPendantPumpGetsZeroFlowHead()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 100));
        graph.AddNode(new JunctionModel(3));
        graph.AddArc(new ValveModel(10, Diameter, 10), 1, 2);
        var pump = new PumpModel(11, [200.0, -0.01, -2e-5]);
        graph.AddArc(pump, 2, 3);
        graph.AddArc(new ValveModel(12, Diameter, 10) { IsClosed = true }, 3, 2);
        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Tight);

        var density = Properties.CreateState(Mix, (Pressure(graph, 2) + Pressure(graph, 3)) / 2, Temperature).Density;
        Assert.Multiple(() =>
        {
            Assert.That(pump.InletFlow.MassFlowRate, Is.Zero);
            Assert.That(pump.OutletFlow.MassFlowRate, Is.Zero);
            Assert.That(Pressure(graph, 3), Is.EqualTo(Pressure(graph, 2) + density * Gravity * 200).Within(1e-5));
            Assert.That(Math.Abs(pump.SolveHydraulic().Factor), Is.LessThanOrEqualTo(Tight.PressureAccuracy));
            Assert.That(solver.Diagnostics.PeeledNodes, Is.EqualTo(1));
            Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
        });
    }

    // valve 10 → node 3 → valves 11, 12 → nodes 4, 5 → closed valves back to node 2: the whole pendant tree leaves the
    // nodal system, only node 2 stays.
    [Test]
    public void SteadyPendantSubtreeIsPeeled()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 100));
        foreach (var id in new long[] { 3, 4, 5 })
            graph.AddNode(new JunctionModel(id));
        graph.AddArc(new ValveModel(9, Diameter, 10), 1, 2);
        var valves = new[] { new ValveModel(10, Diameter, 10), new ValveModel(11, Diameter, 10), new ValveModel(12, Diameter, 10) };
        graph.AddArc(valves[0], 2, 3);
        graph.AddArc(valves[1], 3, 4);
        graph.AddArc(valves[2], 5, 3);
        graph.AddArc(new ValveModel(13, Diameter, 10) { IsClosed = true }, 4, 2);
        graph.AddArc(new ValveModel(14, Diameter, 10) { IsClosed = true }, 5, 2);
        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Tight);

        Assert.Multiple(() =>
        {
            Assert.That(solver.Diagnostics.PeeledNodes, Is.EqualTo(3));
            Assert.That(solver.System!.RowCount, Is.EqualTo(4 - 3));
            foreach (var valve in valves)
                Assert.That((valve.InletFlow.MassFlowRate, valve.OutletFlow.MassFlowRate), Is.EqualTo((0.0, 0.0)));
            foreach (var id in new long[] { 3, 4, 5 })
                Assert.That(Pressure(graph, id), Is.EqualTo(Pressure(graph, 2)).Within(Tight.PressureAccuracy));
            Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
        });
    }

    // A zero-flow junction inside the line and a pendant node with a demand are no dead ends: the system keeps every free
    // node, so the arcs, rows and results are those of the solver without the elimination.
    [Test]
    public void NoDeadEndsKeepsFullSystem()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 100));
        graph.AddNode(ConsumerModel.FromMassFlowRate(4, 10));
        graph.AddArc(new ValveModel(10, Diameter, 10), 1, 2);
        graph.AddArc(new ValveModel(11, Diameter, 10), 2, 3);
        graph.AddArc(new ValveModel(12, Diameter, 10), 3, 4);
        Bind(graph);
        var network = ComputationalNetwork.BuildSteady(graph);
        var solver = new HydraulicSolver();

        solver.Solve(network, Tight, CancellationToken.None);

        Assert.That(solver.Diagnostics.PeeledNodes, Is.Zero);
        Assert.That(solver.System!.RowCount, Is.EqualTo(3));
    }

    // In a dynamic step a pendant chain of valves without a wave pipe carries exactly zero flow as well; the reopening of
    // the closed end rebuilds the structure and drops the peeling.
    [Test]
    public void DynamicPendantWithoutWavePipeIsPeeled()
    {
        var (graph, consumer) = WaveLineWithJunction();
        graph.AddNode(new JunctionModel(5));
        graph.AddNode(new JunctionModel(6));
        var first = new ValveModel(30, Diameter, 2);
        var second = new ValveModel(31, Diameter, 2);
        var closed = new ValveModel(32, Diameter, 2) { IsClosed = true };
        graph.AddArc(first, 2, 5);
        graph.AddArc(second, 5, 6);
        graph.AddArc(closed, 6, 2);
        Bind(graph, Pin);
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, Tight);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });
        consumer.SetBoundary(390);

        for (var step = 0; step < 3; step++)
        {
            solver.Step(1, Tight);
            Assert.Multiple(() =>
            {
                Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.EqualTo(2));
                Assert.That((first.InletFlow.MassFlowRate, second.OutletFlow.MassFlowRate), Is.EqualTo((0.0, 0.0)));
                Assert.That(Pressure(graph, 5), Is.EqualTo(Pressure(graph, 2)).Within(Tight.PressureAccuracy));
                Assert.That(Pressure(graph, 6), Is.EqualTo(Pressure(graph, 2)).Within(Tight.PressureAccuracy));
            });
        }

        closed.IsClosed = false;
        solver.Step(1, Tight);
        Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.Zero);
    }

    // A wave pipe anchors the pressures of its ends in a time step, so the peeling stops at it: the pendant valve and the
    // short wave pipe behind it stay in the nodal system.
    [Test]
    public void DynamicPendantWithWavePipeStaysInSystem()
    {
        var (graph, consumer) = WaveLineWithJunction();
        graph.AddNode(new JunctionModel(7));
        graph.AddNode(new JunctionModel(8));
        graph.AddArc(new ValveModel(40, Diameter, 2), 2, 7);
        graph.AddArc(WavePipe(41, Horizontal(1000, 500)), 7, 8);
        graph.AddArc(new ValveModel(42, Diameter, 2) { IsClosed = true }, 8, 2);
        Bind(graph, Pin);
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, Tight);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });
        consumer.SetBoundary(390);

        solver.Step(1, Tight);

        Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.Zero);
        Assert.That(solver.Time, Is.EqualTo(1));
    }

    // A pendant consumer behind a valve (no wave pipe) is a dead end only while its demand is exactly zero: switching the
    // demand on and off again rebuilds the structure each time, drops and restores the peeling and keeps node 2 balanced.
    [Test]
    public void DynamicPendantConsumerDemandToggleRebuildsStructure()
    {
        const double demand = 10;
        var (graph, _) = WaveLineWithJunction();
        var pendant = ConsumerModel.FromMassFlowRate(5, 0);
        graph.AddNode(pendant);
        var valve = new ValveModel(30, Diameter, 2);
        graph.AddArc(valve, 2, 5);
        Bind(graph, Pin);
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, Tight);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });
        hydraulic.Diagnostics.Enabled = true;
        solver.Step(1, Tight);
        var builds = hydraulic.Diagnostics.StructureBuilds;
        Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.EqualTo(1));

        pendant.SetBoundary(demand);
        solver.Step(1, Tight);
        Assert.Multiple(() =>
        {
            Assert.That(hydraulic.Diagnostics.StructureBuilds, Is.EqualTo(builds + 1));
            Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.Zero);
            Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(demand).Within(Tight.FlowRateAccuracy));
            Assert.That(NodeImbalance(graph, 2), Is.Zero.Within(1e-9));
        });

        pendant.SetBoundary(0);
        solver.Step(1, Tight);
        Assert.Multiple(() =>
        {
            Assert.That(hydraulic.Diagnostics.StructureBuilds, Is.EqualTo(builds + 2));
            Assert.That(hydraulic.Diagnostics.PeeledNodes, Is.EqualTo(1));
            Assert.That((valve.InletFlow.MassFlowRate, valve.OutletFlow.MassFlowRate), Is.EqualTo((0.0, 0.0)));
            Assert.That(Pressure(graph, 5), Is.EqualTo(Pressure(graph, 2)).Within(Tight.PressureAccuracy));
            Assert.That(NodeImbalance(graph, 2), Is.Zero.Within(1e-9));
        });
    }

    // A pendant inclined multi-segment pipe to a zero-offtake node, both arc orientations, uphill and downhill: the
    // profile is built at zero flow from the root, so the end holds p_root − ∫ρ(p) g dz with the compressible density.
    [TestCase(false, 200.0)]
    [TestCase(false, -200.0)]
    [TestCase(true, 200.0)]
    [TestCase(true, -200.0)]
    public void SteadyPendantInclinedPipeHoldsHydrostaticHead(bool reversed, double rise)
    {
        const double length = 10_000;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 100));
        graph.AddNode(new JunctionModel(3));
        graph.AddArc(new ValveModel(10, Diameter, 10), 1, 2);
        // The node 3 end of the pipe lies `rise` metres above node 2 in both orientations.
        var (from, to, start, end) = reversed ? (3L, 2L, rise, 0.0) : (2L, 3L, 0.0, rise);
        var geometry = new PipeGeometry(length, Diameter, Roughness, 1000,
            [new ElevationPoint(0, start), new ElevationPoint(length, end)]);
        var pipe = new PipeModel(11, geometry, PipeMode.QuasiSteady, Wall);
        graph.AddArc(pipe, from, to);
        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Tight);

        var root = Pressure(graph, 2);
        var expected = Hydrostatic(root, rise);
        var incompressible = root - Properties.CreateState(Mix, root, Temperature).Density * Gravity * rise;
        Assert.Multiple(() =>
        {
            Assert.That(pipe.SegmentCount, Is.EqualTo(10));
            Assert.That(solver.Diagnostics.PeeledNodes, Is.EqualTo(1));
            Assert.That((pipe.InletFlow.MassFlowRate, pipe.OutletFlow.MassFlowRate), Is.EqualTo((0.0, 0.0)));
            Assert.That(pipe.MassFlowRates, Is.All.EqualTo(0.0));
            // The segment law averages the density over 20 m of rise; that quadrature error is ~2e-3 Pa in total.
            Assert.That(Pressure(graph, 3), Is.EqualTo(expected).Within(1e-2));
            // The density correction is resolved: the incompressible estimate is off by far more than the tolerance.
            Assert.That(Math.Abs(incompressible - expected), Is.GreaterThan(100));
            Assert.That(solver.CheckResiduals(graph, Tight), Is.True);
        });
    }

    /// <summary>Pressure after a rise of <paramref name="rise"/> metres at rest: dp/dz = −ρ(p) g by RK4, 10⁴ steps.</summary>
    private static double Hydrostatic(double pressure, double rise)
    {
        const int steps = 10_000;
        var h = rise / steps;
        double Slope(double p) => -Properties.CreateState(Mix, p, Temperature).Density * Gravity;
        for (var i = 0; i < steps; i++)
        {
            var k1 = Slope(pressure);
            var k2 = Slope(pressure + h / 2 * k1);
            var k3 = Slope(pressure + h / 2 * k2);
            var k4 = Slope(pressure + h * k3);
            pressure += h / 6 * (k1 + 2 * k2 + 2 * k3 + k4);
        }

        return pressure;
    }

    /// <summary>Mass inflow minus outflow of the arc ends at node <paramref name="id"/>, kg/s.</summary>
    private static double NodeImbalance(Graph graph, long id)
    {
        var balance = 0.0;
        foreach (var arc in graph.Arcs)
        {
            if (arc.End.Id == id)
                balance += arc.Model!.OutletFlow.MassFlowRate;
            if (arc.Start.Id == id)
                balance -= arc.Model!.InletFlow.MassFlowRate;
        }

        return balance;
    }

    /// <summary>Producer 1 — wave pipe 10 km — junction 2 — wave pipe 10 km — consumer 3 (300 kg/s).</summary>
    private static (Graph Graph, ConsumerModel Consumer) WaveLineWithJunction()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, Horizontal(10_000, 1000)), 1, 2);
        graph.AddArc(WavePipe(11, Horizontal(10_000, 1000)), 2, 3);
        return (graph, consumer);
    }

    private static double Pressure(Graph graph, long id) =>
        graph.Nodes.Single(node => node.Id == id).Model!.CalcFlow.Pressure;
}
