using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Pipes;

namespace HydroNet.Models.Tests.Pipes;

/// <summary>Calculation pipes of a pipe description for tests.</summary>
internal static class PipeTestExtensions
{
    /// <summary>The steady calculation pipe: segment laws over the description profile.</summary>
    public static ISegmentedArc Steady(this PipeModel pipe) => (ISegmentedArc)pipe.CreateCalculation(CalculationKind.Steady);

    /// <summary>A new wave calculation pipe; it takes over the description profile once frozen.</summary>
    public static IWaveArc NewWave(this PipeModel pipe) => (IWaveArc)pipe.CreateCalculation(CalculationKind.Wave);

    /// <summary>The law of a single-segment pipe at the description's end states, as the former whole-pipe law.</summary>
    public static ArcParameters SolveSingleSegment(this PipeModel pipe) =>
        pipe.Steady().SolveSegment(0, pipe.InletFlow.Pressure, pipe.OutletFlow.Pressure, pipe.InletFlow.MassFlowRate);
}
