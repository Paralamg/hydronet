using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Acceptance.AcceptanceSupport;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Acceptance;

/// <summary>
/// Stage 4.1 part 6: reservoir — pipe L = (40 + f)·500 m, D = 0.5 m — outlet with a prescribed mass flow that closes
/// from 300 kg/s to zero in Tc after 1 s. The wave pipe is MOC2 on N·cΔt plus a Preissmann remainder at the outlet
/// (the prototype's "split"). Error: max |p_out − p_ref| over the working steps, relative to the Joukowsky rise
/// (c/S)·300, with the reference on cells eight times shorter.
/// </summary>
[Category("Acceptance")]
[Explicit("Acceptance against the prototype of stage 4.1; run with --filter Category=Acceptance")]
public class NoncommensuratePipeAcceptanceTests
{
    private const double Flow = 300, StartTime = 1, EndTime = 150;

    // Prototype errors: results/06-noncommensurate.md, variant "split", column E_inf (outlet pressure / Joukowsky).
    // A pipe with a Preissmann remainder may exceed the prototype by RemainderMargin: its ends and the junction keep
    // the new-point friction linearized about the accepted flow (the network needs linear end laws), while the
    // prototype solves them exactly. A commensurate pipe is held to the prototype number itself.
    private const double RemainderMargin = 1.25;

    [TestCase(5.0, 500.0, 0.05, 2.03e-3)]
    [TestCase(5.0, 500.0, 0.2, 4.18e-3)]
    [TestCase(5.0, 500.0, 0.5, 5.28e-3)]
    [TestCase(5.0, 500.0, 0.8, 4.34e-3)]
    [TestCase(5.0, 200.0, 0.05, 4.92e-4)]
    [TestCase(5.0, 200.0, 0.2, 6.94e-4)]
    [TestCase(5.0, 200.0, 0.5, 7.34e-4)]
    [TestCase(5.0, 200.0, 0.8, 8.23e-5)]
    [TestCase(1.0, 500.0, 0.05, 6.08e-2)]
    [TestCase(1.0, 500.0, 0.2, 1.07e-1)]
    [TestCase(1.0, 500.0, 0.5, 1.47e-1)]
    [TestCase(1.0, 500.0, 0.8, 1.18e-1)]
    [TestCase(1.0, 200.0, 0.05, 1.21e-2)]
    [TestCase(1.0, 200.0, 0.2, 1.89e-2)]
    [TestCase(1.0, 200.0, 0.5, 1.77e-2)]
    [TestCase(1.0, 200.0, 0.8, 4.90e-4)]
    public void OutletPressureWithinPrototypeError(double closure, double cell, double fraction, double prototype)
    {
        var length = (40 + fraction) * 500;
        var (error, grid) = Measure(length, closure, cell, remainderAtReservoir: false);
        var threshold = grid.RemainderLength > 0 ? RemainderMargin * prototype : prototype;
        TestContext.Out.WriteLine($"Tc = {closure} s, cΔt = {cell} m, L = {length} m: N = {grid.CharacteristicSegments}, " +
            $"r = {grid.RemainderLength:F1} m, E_inf = {error:E2} (prototype {prototype:E2}, ratio {error / prototype:F2})");
        Assert.That(error, Is.LessThanOrEqualTo(threshold));
    }

    // Placement of the remainder (design: at the arc outlet). The plan asks the user to revisit it if the remainder at
    // the reservoir end is better by more than 1.5 times in at least half of the variants with a remainder.
    [Test]
    public void RemainderAtOutletIsNotMuchWorse()
    {
        var much = 0;
        var variants = 0;
        foreach (var closure in new[] { 5.0, 1.0 })
        foreach (var cell in new[] { 500.0, 200.0 })
        foreach (var fraction in new[] { 0.05, 0.2, 0.5, 0.8 })
        {
            var length = (40 + fraction) * 500;
            var (outlet, grid) = Measure(length, closure, cell, remainderAtReservoir: false);
            if (grid.RemainderLength == 0)
                continue;
            var (reservoir, _) = Measure(length, closure, cell, remainderAtReservoir: true);
            variants++;
            if (outlet > 1.5 * reservoir)
                much++;
            TestContext.Out.WriteLine($"Tc = {closure} s, cΔt = {cell} m, r = {grid.RemainderLength:F0} m: at the valve " +
                $"{outlet:E2}, at the reservoir {reservoir:E2}, ratio {outlet / reservoir:F2}");
        }

        Assert.That(much, Is.LessThan((variants + 1) / 2));
    }

    // Without friction the method of characteristics at Cr = 1 carries the waves exactly, so a commensurate pipe on
    // the working grid repeats the eight times finer one to round-off.
    [TestCase(5.0)]
    [TestCase(1.0)]
    public void CommensuratePipeWithoutFrictionIsExact(double closure)
    {
        var (error, grid) = Measure(20_400, closure, 200, remainderAtReservoir: false, frictionless: true);
        Assert.That(grid.RemainderLength, Is.Zero);
        Assert.That(error, Is.LessThan(1e-9));
    }

    /// <param name="remainderAtReservoir">
    /// Reverse the arc (valve node → reservoir node): the Preissmann remainder, which sits at the arc outlet, is then
    /// at the reservoir end, away from the closure.
    /// </param>
    /// <param name="frictionless">Scale the friction down to 1e-12 of the real one.</param>
    /// <param name="endTime">End of the run, s.</param>
    internal static (double Error, Abstractions.Waves.WaveGrid Grid) Measure(double length, double closure, double cell,
        bool remainderAtReservoir, bool frictionless = false, double endTime = EndTime)
    {
        var (graph, pipe, outlet) = Line(length, remainderAtReservoir, frictionless);
        var c = WaveSpeedOf(pipe);
        var dt = cell / c;
        var steps = (int)Math.Round(endTime / dt);
        var working = Outlet(graph, outlet, dt, steps, 1, closure, out var solver);
        var (reference, _, refOutlet) = Line(length, remainderAtReservoir, frictionless);
        var fine = Outlet(reference, refOutlet, dt / ReferenceRefinement, steps * ReferenceRefinement,
            ReferenceRefinement, closure, out _);
        var joukowsky = c / Area * Flow;
        var error = working.Zip(fine, (a, b) => Math.Abs(a - b)).Max() / joukowsky;
        return (error, solver.Grids.Single());
    }

    private static List<double> Outlet(Graph graph, ConsumerModel outlet, double timeStep, int steps, int recordEvery,
        double closure, out DynamicSolver solver)
    {
        var pressures = new List<double>();
        solver = Run(graph, timeStep, steps, recordEvery,
            t => outlet.SetBoundary(Ramp(t, StartTime, closure, Flow, 0)),
            _ => pressures.Add(outlet.CalcFlow.Pressure));
        return pressures;
    }

    private static (Graph, PipeModel, ConsumerModel) Line(double length, bool remainderAtReservoir, bool frictionless)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var outlet = ConsumerModel.FromMassFlowRate(2, Flow);
        graph.AddNode(outlet);
        var pipe = frictionless
            ? new PipeModel(7, Horizontal(length, 500), PipeMode.Wave, Wall, resistanceMultiplier: 1e-12)
            : WavePipe(7, Horizontal(length, 500));
        if (remainderAtReservoir)
            graph.AddArc(pipe, 2, 1);
        else
            graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe, outlet);
    }
}
