using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;


namespace HydroNet.Models.Pipes;

/// <summary>
/// Стационарная расчётная труба: закон сегментов и профиль описания <see cref="PipeModel"/> без собственного
/// состояния.
/// </summary>
/// <param name="pipe">Описание трубы.</param>
internal sealed class SteadyPipe(PipeModel pipe) : ISegmentedArc, IRestorableArc
{
    public object SaveAcceptedState() => pipe.CaptureProfile();

    public void RestoreAcceptedState(object state) => pipe.RestoreProfile((PipeModel.Profile)state);

    /// <inheritdoc/>
    public int SegmentCount => pipe.SegmentCount;

    /// <inheritdoc/>
    public bool HasProfile => pipe.HasProfile;

    /// <inheritdoc/>
    public ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate) =>
        pipe.SolveSegment(segment, inletPressure, outletPressure, massFlowRate);

    /// <inheritdoc/>
    public double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale) =>
        pipe.GetSegmentZeroFlowSlope(segment, inletPressure, outletPressure, pressureScale);

    /// <inheritdoc/>
    public double GetPointPressure(int point) => pipe.GetPointPressure(point);

    /// <inheritdoc/>
    public double GetSegmentMassFlowRate(int segment) => pipe.GetSegmentMassFlowRate(segment);

    /// <inheritdoc/>
    public void SetSteadyProfile(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates) =>
        pipe.SetSteadyProfile(pointPressures, segmentMassFlowRates);

    /// <inheritdoc/>
    public void ClearProfile() => pipe.ClearProfile();
}
