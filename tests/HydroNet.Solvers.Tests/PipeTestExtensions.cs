using HydroNet.Abstractions.Solvers;
using HydroNet.Models;

namespace HydroNet.Solvers.Tests;

/// <summary>Calculation pipes of a pipe description for tests.</summary>
internal static class PipeTestExtensions
{
    /// <summary>The steady calculation pipe: segment laws over the description profile.</summary>
    public static ISegmentedArc Steady(this PipeModel pipe) => (ISegmentedArc)pipe.CreateCalculation(CalculationKind.Steady);

    /// <summary>A new wave calculation pipe; it takes over the description profile once frozen.</summary>
    public static IWaveArc NewWave(this PipeModel pipe) => (IWaveArc)pipe.CreateCalculation(CalculationKind.Wave);
}
