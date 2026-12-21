using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;

namespace HydroNet.Solvers.Tests;

/// <summary>Initialization of the dynamic solver for tests that need a known wave grid.</summary>
internal static class DynamicSolverTestExtensions
{
    /// <summary>
    /// Initializes with the internal step that makes the cells of the first wave pipe coincide with its geometry
    /// segments (Δt = Δx/c), so that its steady profile is the equilibrium of the scheme; returns that step.
    /// Without wave pipes the step is 1 s.
    /// </summary>
    public static double InitializeOnGeometryGrid(this DynamicSolver solver, Graph graph, double time = 0)
    {
        var pipe = graph.Arcs.Select(arc => arc.Model).OfType<PipeModel>().FirstOrDefault(p => p.Mode == PipeMode.Wave);
        var step = pipe is null || !pipe.HasProfile
            ? 1
            : pipe.Coordinates[1] / ((IWaveArc)pipe.CreateCalculation(CalculationKind.Wave)).EstimateWaveSpeed();
        solver.InitializeWithTimeStep(graph, step, time);
        return step;
    }
}
