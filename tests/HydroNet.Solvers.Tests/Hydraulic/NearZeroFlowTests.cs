using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Hydraulic;

// Quadratic laws (valves, pumps) have a vanishing flow derivative at zero flow, so their Newton conductance 1/|F_G|
// near zero flow is unbounded. The scaling bench failed with "numerically singular matrix" whenever such an arc carried
// a tiny flow next to soft arcs (wave pipe ends, long pipes); these networks are the minimal reductions.
public class NearZeroFlowTests
{
    private const double ValveXi = 0.15;

    // Symptoms 1 and 4 of the bench: a standby unit behind an open valve ends in a short wave pipe, so a dynamic step
    // keeps it in the nodal system. A slow transient on the line makes the valve carry 1e-8..1e-3 kg/s, where the
    // tangent of its law is orders stiffer than the wave impedance of the pipe behind it.
    // With three or more valves in series the middle ones border only valves as stiff as themselves: the first pass of
    // the stiffness limit leaves them alone and the chain stays singular, so the limit is carried inward pass by pass.
    [TestCase(1, 1e-3)]
    [TestCase(1, 1e-4)]
    [TestCase(1, 1e-5)]
    [TestCase(3, 1e-3)]
    [TestCase(3, 1e-4)]
    [TestCase(3, 1e-5)]
    [TestCase(5, 1e-4)]
    public void DynamicPendantValvesBeforeShortWavePipeSurviveSlowTransient(int count, double rate)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, Horizontal(10_000, 1000)), 1, 2);
        graph.AddArc(WavePipe(11, Horizontal(10_000, 1000)), 2, 3);
        var valves = new ValveModel[count];
        var node = 2L;
        for (var index = 0; index < count; index++)
        {
            graph.AddNode(new JunctionModel(4 + index));
            valves[index] = new ValveModel(12 + index, Diameter, ValveXi);
            graph.AddArc(valves[index], node, node = 4 + index);
        }

        graph.AddNode(new JunctionModel(node + 1));
        var spool = WavePipe(100, Horizontal(8, 8));
        graph.AddArc(spool, node, node + 1);
        Bind(graph);
        var options = new HydraulicOptions { MaxIterations = 200 };
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, options);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500 });
        hydraulic.Diagnostics.Enabled = true;

        for (var step = 0; step < 60; step++)
        {
            consumer.SetBoundary(300 - Math.Min(step, 30) * rate);
            solver.Step(1, options);
            Assert.Multiple(() =>
            {
                Assert.That(valves[^1].OutletFlow.MassFlowRate,
                    Is.EqualTo(spool.InletFlow.MassFlowRate).Within(options.FlowRateAccuracy), $"step {step}");
                // CheckResiduals measures only steady states, so the dynamic step is checked by the laws of the valves
                // and the balance of the junction they hang on.
                foreach (var valve in valves)
                    Assert.That(Math.Abs(valve.SolveHydraulic().Factor), Is.LessThanOrEqualTo(options.PressureAccuracy),
                        $"step {step}, valve {valve.Id}");
                Assert.That(JunctionImbalance(graph, 2), Is.Zero.Within(1e-6), $"step {step}");
            });
        }

        Assert.Multiple(() =>
        {
            Assert.That(solver.Time, Is.EqualTo(60));
            Assert.That(hydraulic.Diagnostics.LimitedArcs, Is.Positive);
        });
        // The steady state at the final demand still converges and passes the residual check.
        hydraulic.Solve(graph, options);
        Assert.That(hydraulic.CheckResiduals(graph, options), Is.True);
    }

    // The stiffness limit acts only near zero flow. At an ordinary flow the tangent conductance of an open line valve
    // between two wave pipes is still 1e4..3e4 times the wave impedance of a pipe end, and an ungated limit made every
    // step of a slow transient take a second Newton correction. Unlimited, the first correction of each step balances
    // it, and the second, confirming one is below the tolerance: at most two corrections per step (2.8 with the limit).
    [TestCase(50.0)]
    [TestCase(100.0)]
    public void OrdinaryFlowThroughValveBetweenWavePipesIsNotLimited(double flow)
    {
        const int steps = 60;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        var consumer = ConsumerModel.FromMassFlowRate(4, flow);
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, Horizontal(10_000, 1000)), 1, 2);
        graph.AddArc(new ValveModel(11, Diameter, ValveXi), 2, 3);
        graph.AddArc(WavePipe(12, Horizontal(10_000, 1000)), 3, 4);
        Bind(graph);
        var options = new HydraulicOptions { MaxIterations = 200 };
        var hydraulic = new HydraulicSolver();
        hydraulic.Solve(graph, options);
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 1000 });
        hydraulic.Diagnostics.Enabled = true;

        for (var step = 0; step < steps; step++)
        {
            consumer.SetBoundary(flow * (1 - 0.1 * Math.Min(step, 30) / 30));
            solver.Step(1, options);
        }

        Assert.Multiple(() =>
        {
            Assert.That(hydraulic.Diagnostics.LimitedArcs, Is.Zero);
            Assert.That(hydraulic.Diagnostics.Iterations,
                Is.LessThanOrEqualTo(2 * steps * Math.Round(1 / solver.TimeStep)));
        });
    }

    // Symptom 2 of the bench: a cold start with zero flows and equal pressures. The valves of a station have no residual
    // at all, while the hilly pipes between stations carry a hydrostatic one; a secant at the roundoff of the pressures
    // made the valve groups stiffer than the pipes by about eight orders.
    [Test]
    public void ColdStartWithValveGroupsBetweenHillyPipesConverges()
    {
        const int sections = 20, valves = 8;
        const double demand = 100;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var (id, arcId, node) = (2L, 1L, 1L);
        for (var section = 0; section < sections; section++)
        {
            for (var valve = 0; valve < valves; valve++)
            {
                graph.AddNode(new JunctionModel(id));
                graph.AddArc(new ValveModel(arcId++, Diameter, ValveXi), node, id);
                node = id++;
            }

            graph.AddNode(section == sections - 1 ? ConsumerModel.FromMassFlowRate(id, demand) : new JunctionModel(id));
            graph.AddArc(new PipeModel(arcId++, Hilly(30_000, 50)), node, id);
            node = id++;
        }

        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph);

        Assert.Multiple(() =>
        {
            foreach (var arc in graph.Arcs)
                Assert.That(arc.Model!.InletFlow.MassFlowRate, Is.EqualTo(demand).Within(1e-6));
            Assert.That(solver.CheckResiduals(graph, new HydraulicOptions()), Is.True);
        });
    }

    // Symptom 3 of the bench: a crossover with a line valve joins two lines at nearly equal pressures, so the valve
    // carries a tiny flow, from rest or from a tiny initial flow.
    [TestCase(1e-3, 0.0)]
    [TestCase(1e-6, 1e-6)]
    [TestCase(1e-4, 1e-5)]
    [TestCase(1e-2, 1e-6)]
    public void CrossoverValveWithTinyFlowConverges(double imbalance, double initialFlow)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ProducerModel.FromPressure(2, Pin - imbalance, Mix, Temperature));
        foreach (var id in new long[] { 3, 4, 5, 6 })
            graph.AddNode(new JunctionModel(id));
        graph.AddNode(ConsumerModel.FromMassFlowRate(7, 100));
        graph.AddNode(ConsumerModel.FromMassFlowRate(8, 100));
        graph.AddArc(new PipeModel(1, Hilly(30_000, 30)), 1, 3);
        graph.AddArc(new PipeModel(2, Hilly(30_000, 30)), 2, 4);
        graph.AddArc(new PipeModel(3, Hilly(30_000, 30)), 3, 7);
        graph.AddArc(new PipeModel(4, Hilly(30_000, 30)), 4, 8);
        graph.AddArc(new PipeModel(5, Hilly(30_000, 10)), 3, 5);
        var valve = new ValveModel(6, Diameter, ValveXi);
        graph.AddArc(valve, 5, 6);
        graph.AddArc(new PipeModel(7, Hilly(30_000, 10)), 6, 4);
        Bind(graph);
        foreach (var arc in graph.Arcs)
        {
            var flow = arc.Id is 5 or 6 or 7 ? initialFlow : 100;
            arc.Model!.InletFlow = arc.Model.InletFlow with { MassFlowRate = flow };
            arc.Model.OutletFlow = arc.Model.OutletFlow with { MassFlowRate = flow };
        }

        var solver = new HydraulicSolver();
        var options = new HydraulicOptions();

        solver.Solve(graph, options);

        Assert.That(solver.CheckResiduals(graph, options), Is.True);
    }

    // The stiffness limit changes only the Newton slope, never the law: a small real flow is still resolved exactly.
    // The first valve is 1e6 times less resistive than the second, so its tangent conductance at the common flow exceeds
    // the limit relative to the second one by two orders, and a drop of 2^-20 Pa (exact in double at 5 MPa) still drives
    // the analytic flow.
    [Test]
    public void StiffnessLimitKeepsSmallFlowExact()
    {
        const double lowXi = 1e-4, highXi = 100;
        var drop = Math.ScaleB(1.0, -20);
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(ConsumerModel.FromPressure(3, Pin - drop));
        var low = new ValveModel(4, Diameter, lowXi);
        graph.AddArc(low, 1, 2);
        graph.AddArc(new ValveModel(5, Diameter, highXi), 2, 3);
        Bind(graph);
        var solver = new HydraulicSolver();

        solver.Solve(graph, Tight);

        var density = Properties.CreateState(Mix, Pin, Temperature).Density;
        var expected = density * Area * Math.Sqrt(2 * drop / (density * (lowXi + highXi)));
        Assert.That(low.InletFlow.MassFlowRate, Is.EqualTo(expected).Within(1e-9 * expected));
    }

    /// <summary>Mass inflow minus outflow of the arc ends at node <paramref name="id"/>, kg/s.</summary>
    private static double JunctionImbalance(Graph graph, long id)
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

    private static PipeGeometry Hilly(double length, double amplitude) =>
        new(length, Diameter, Roughness, 2000,
        [
            new ElevationPoint(0, 0), new ElevationPoint(length / 4, amplitude), new ElevationPoint(length / 2, 0),
            new ElevationPoint(3 * length / 4, -amplitude), new ElevationPoint(length, 0)
        ]);
}
