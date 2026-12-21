using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;


namespace HydroNet.Models.Pipes.Wave;

/// <summary>
/// Стационарное представление построенной волновой трубы: сегменты её сетки с замороженными свойствами. Нужен для
/// начального равновесия волнового расчёта; профиль пишется в принятый слой волновой трубы.
/// </summary>
internal sealed class WaveSteadyView(WavePipe wave) : ISegmentedArc
{
    public int SegmentCount => wave.SteadySegmentCount;

    public bool HasProfile => wave.IsBuilt;

    public ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate)
    {
        CommunityToolkit.Diagnostics.Guard.IsInRange(segment, 0, SegmentCount);
        return wave.SteadySegmentLaw(segment, inletPressure - outletPressure, massFlowRate);
    }

    public double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale)
    {
        CommunityToolkit.Diagnostics.Guard.IsInRange(segment, 0, SegmentCount);
        return wave.SteadyZeroFlowSlope(segment, pressureScale);
    }

    public double GetPointPressure(int point) => wave.AcceptedPressures[point];

    public double GetSegmentMassFlowRate(int segment) =>
        0.5 * (wave.AcceptedFlows[segment] + wave.AcceptedFlows[segment + 1]);

    public void SetSteadyProfile(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates)
    {
        CommunityToolkit.Diagnostics.Guard.IsNotNull(pointPressures);
        CommunityToolkit.Diagnostics.Guard.IsNotNull(segmentMassFlowRates);
        wave.SetSteadyLayer(pointPressures, segmentMassFlowRates);
    }

    public void ClearProfile() =>
        throw new NotSupportedException("Стационарное представление волновой трубы не сбрасывает её слой.");
}
