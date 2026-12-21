using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Tests.Dynamic;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Acceptance;

/// <summary>
/// Shared pieces of the acceptance scenarios of stage 4.1: the event ramps of the prototype and runs of a scenario on a
/// working grid and on a reference grid eight times finer. Like the prototype's reference, the reference steps with its
/// own step and reads the events at every step, so it sees the smooth ramps rather than the working staircase; the
/// moments of the working steps are common to both.
/// </summary>
internal static class AcceptanceSupport
{
    /// <summary>Refinement of the reference: Δt_ref = Δt / 8, so the cells are eight times shorter.</summary>
    public const int ReferenceRefinement = 8;

    /// <summary>Smoothstep ramp of the prototype (net_experiments.ramp): v0 before t0, v1 after t0 + duration.</summary>
    public static double Ramp(double t, double t0, double duration, double v0, double v1)
    {
        var s = Math.Clamp((t - t0) / duration, 0, 1);
        return v0 + (v1 - v0) * s * s * (3 - 2 * s);
    }

    /// <summary>Wave speed of a wave pipe at the mean pressure of its steady profile, m/s.</summary>
    public static double WaveSpeedOf(PipeModel pipe) =>
        ((IWaveArc)pipe.CreateCalculation(CalculationKind.Wave)).EstimateWaveSpeed();

    /// <summary>
    /// Binds the graph with the pressure guess of each node by id and a common flow guess, then solves it steadily.
    /// </summary>
    public static void SolveSteady(Graph graph, Func<long, double> pressureGuess, double flowGuess)
    {
        Bind(graph);
        foreach (var node in graph.Nodes)
        {
            var model = node.Model!;
            var pressure = model.BorderType == NodeBorderType.Pressure ? model.Flow.Pressure : pressureGuess(model.Id);
            model.CalcFlow = new Flow(pressure, model.Flow.MassFlowRate, Temperature, Mix).Bind(Properties);
        }

        foreach (var arc in graph.Arcs)
        {
            arc.Model!.InletFlow = new Flow(pressureGuess(arc.Start.Model!.Id), flowGuess, Temperature, Mix)
                .Bind(Properties);
            arc.Model.OutletFlow = new Flow(pressureGuess(arc.End.Model!.Id), flowGuess, Temperature, Mix)
                .Bind(Properties);
        }

        new HydraulicSolver().Solve(graph, Tight);
    }

    /// <summary>
    /// Runs <paramref name="steps"/> steps of <paramref name="timeStep"/>, each one internal step. Before every step
    /// <paramref name="events"/> sets the boundaries for the end time of the step; after every
    /// <paramref name="recordEvery"/>-th step (and at the start) <paramref name="record"/> reads the state.
    /// </summary>
    public static DynamicSolver Run(Graph graph, double timeStep, int steps, int recordEvery,
        Action<double> events, Action<DynamicSolver> record)
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeWithTimeStep(graph, timeStep);
        record(solver);
        for (var i = 1; i <= steps; i++)
        {
            events(i * timeStep);
            solver.Step(timeStep, DynamicSolverTests.Tight);
            if (i % recordEvery == 0)
                record(solver);
        }

        return solver;
    }
}
