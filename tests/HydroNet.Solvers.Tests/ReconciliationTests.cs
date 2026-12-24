using System.Globalization;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests;

/// <summary>
/// Numerical reconciliation of the nodal solver against reference values recorded on the code before the
/// two-port refactoring (integration plan, "Протокол численной сверки").
/// </summary>
/// <remarks>
/// Each scenario writes every node pressure and external flow, every arc end state and every pipe profile point
/// after each solve. The reference files in <c>Reconciliation/</c> were produced by the same scenarios: the steady
/// one on commit 16582e3, the transient ones on the stage-3 commit that builds each wave pipe its own grid from a
/// fixed internal step: cells of exactly cΔt with one frozen wave speed per pipe replace the 0.999 Courant margin
/// and the per-segment speeds (this moves them from the deab317 values by up to 2.6e4 Pa and 4.7 kg/s). The valve
/// scenario was recorded once more when the wave calculation started from the discrete equilibrium of the wave grids
/// (a shift of 4e-5 Pa; on grids equal to the geometry the steady profile of the pump line already is that
/// equilibrium). Both transient scenarios were recorded again when the interior points of the method of
/// characteristics started solving the trapezoid friction exactly with λ frozen at a predicted flow (a shift of up to
/// 1.2e4 Pa in the pump line and 6.2e3 Pa in the valve scenario). The steady and valve scenarios were recorded again
/// when the valve law was smoothed near zero flow (a shift of up to 5.0e-3 and 7.0e-3 Pa), and the steady and pump line
/// ones when the pump law was (up to 1.0e-2 Pa).
/// Set the environment variable <c>HYDRONET_RECORD_RECONCILIATION</c> to a directory to write
/// fresh files there instead of comparing.
/// </remarks>
public class ReconciliationTests
{
    /// <summary>Absolute tolerances: the steady and step solves converge to 1e-6 Pa (<see cref="Tight"/>).</summary>
    private const double PressureTolerance = 1e-5, FlowTolerance = 1e-9;

    private static readonly string ReferenceDirectory =
        Path.Combine(TestContext.CurrentContext.TestDirectory, "Reconciliation");

    [Test]
    public void SteadySegmentedNetwork() => Reconcile("steady-segmented", SteadyScenario());

    [Test]
    public void TransientPumpLine() => Reconcile("transient-pump-line", PumpLineScenario());

    [Test]
    public void TransientValveThrottle() => Reconcile("transient-valve", ValveScenario());

    private static void Reconcile(string name, IReadOnlyList<(string Key, double Value, bool IsPressure)> values)
    {
        var record = Environment.GetEnvironmentVariable("HYDRONET_RECORD_RECONCILIATION");
        if (!string.IsNullOrEmpty(record))
        {
            Directory.CreateDirectory(record);
            File.WriteAllLines(Path.Combine(record, name + ".txt"),
                values.Select(v => $"{v.Key} {v.Value.ToString("R", CultureInfo.InvariantCulture)}"));
            Assert.Pass($"recorded {values.Count} values");
        }

        var reference = File.ReadAllLines(Path.Combine(ReferenceDirectory, name + ".txt"))
            .Select(line => line.Split(' '))
            .ToDictionary(parts => parts[0], parts => double.Parse(parts[1], CultureInfo.InvariantCulture));
        Assert.That(values.Select(v => v.Key), Is.EquivalentTo(reference.Keys));

        double pressure = 0, flow = 0;
        string worstPressure = "", worstFlow = "";
        foreach (var (key, value, isPressure) in values)
        {
            var deviation = Math.Abs(value - reference[key]);
            if (isPressure && deviation >= pressure)
                (pressure, worstPressure) = (deviation, key);
            else if (!isPressure && deviation >= flow)
                (flow, worstFlow) = (deviation, key);
        }

        TestContext.Out.WriteLine($"{name}: {values.Count} values, max |Δp| = {pressure:G3} Pa at {worstPressure}, " +
                                  $"max |ΔG| = {flow:G3} kg/s at {worstFlow}");
        Assert.That(pressure, Is.LessThanOrEqualTo(PressureTolerance), worstPressure);
        Assert.That(flow, Is.LessThanOrEqualTo(FlowTolerance), worstFlow);
    }

    /// <summary>Appends all pressures and flows of the graph, labelled by the solve number.</summary>
    private static void Capture(Graph graph, int solve, List<(string, double, bool)> values)
    {
        foreach (var node in graph.Nodes)
        {
            var flow = node.Model!.CalcFlow;
            values.Add(($"{solve}:n{node.Id}:p", flow.Pressure, true));
            values.Add(($"{solve}:n{node.Id}:g", flow.MassFlowRate, false));
        }

        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            values.Add(($"{solve}:a{arc.Id}:in:p", model.InletFlow.Pressure, true));
            values.Add(($"{solve}:a{arc.Id}:in:g", model.InletFlow.MassFlowRate, false));
            values.Add(($"{solve}:a{arc.Id}:out:p", model.OutletFlow.Pressure, true));
            values.Add(($"{solve}:a{arc.Id}:out:g", model.OutletFlow.MassFlowRate, false));
            if (model is not PipeModel { HasProfile: true } pipe)
                continue;
            for (var k = 0; k < pipe.Pressures.Count; k++)
            {
                values.Add(($"{solve}:a{arc.Id}:x{k}:p", pipe.Pressures[k], true));
                values.Add(($"{solve}:a{arc.Id}:x{k}:g", pipe.MassFlowRates[k], false));
            }
        }
    }

    /// <summary>
    /// Producer — segmented pipe — junction; one branch through a valve and a segmented pipe to a pressure consumer,
    /// the other through a pump to a flow consumer; a loop closes the junction to the far end by a third pipe.
    /// </summary>
    private static List<(string, double, bool)> SteadyScenario()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 8e5));
        graph.AddNode(ConsumerModel.FromMassFlowRate(5, 120));
        graph.AddArc(new PipeModel(10, new PipeGeometry(8000, Diameter, Roughness, 1000,
            [new(0, 0), new(3000, 25), new(8000, 5)])), 1, 2);
        graph.AddArc(new ValveModel(20, Diameter, 50), 2, 3);
        graph.AddArc(new PipeModel(11, new PipeGeometry(6000, Diameter, Roughness, 750,
            [new(0, 0), new(6000, -10)])), 3, 4);
        graph.AddArc(new PumpModel(21, [200.0, -0.01, -2e-5]), 2, 5);
        graph.AddArc(new PipeModel(12, new PipeGeometry(4000, 0.4, Roughness, 500,
            [new(0, 0), new(4000, 0)])), 2, 4);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var values = new List<(string, double, bool)>();
        Capture(graph, 0, values);
        return values;
    }

    /// <summary>Producer at 5 MPa — wave pipe 10 km — junction — pump — consumer; demand 300 → 390 kg/s.</summary>
    private static List<(string, double, bool)> PumpLineScenario()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        graph.AddNode(consumer);
        graph.AddArc(WavePipe(10, new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new(0, 0), new(4000, 30), new(10_000, 10)])), 1, 2);
        graph.AddArc(new PumpModel(20, [200.0, -0.01, -2e-5]), 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);

        var values = new List<(string, double, bool)>();
        Capture(graph, 0, values);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        consumer.SetBoundary(390);
        for (var step = 1; step <= 40; step++)
        {
            solver.Step(dt, Tight);
            Capture(graph, step, values);
        }

        return values;
    }

    /// <summary>Producer — wave pipe — valve — wave pipe — pressure consumer; the valve is throttled 100 → 3000.</summary>
    private static List<(string, double, bool)> ValveScenario()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 5e5));
        var valve = new LocalResistanceModel(20, Diameter, 100);
        graph.AddArc(WavePipe(7, Horizontal(5000, 1000)), 1, 2);
        graph.AddArc(valve, 2, 3);
        graph.AddArc(WavePipe(8, Horizontal(5000, 1000)), 3, 4);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);

        var values = new List<(string, double, bool)>();
        Capture(graph, 0, values);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        valve.ResistanceCoefficient = 3000;
        for (var step = 1; step <= 30; step++)
        {
            solver.Step(dt, Tight);
            Capture(graph, step, values);
        }

        return values;
    }
}
