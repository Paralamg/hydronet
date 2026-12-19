using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>
/// Стационарная расчётная труба: закон сегментов и профиль описания <see cref="PipeModel"/> без собственного
/// состояния.
/// </summary>
/// <param name="pipe">Описание трубы.</param>
internal sealed class SteadyPipe(PipeModel pipe) : ISegmentedArc
{
    private readonly ISegmentedArc _pipe = pipe;

    /// <inheritdoc/>
    public int SegmentCount => _pipe.SegmentCount;

    /// <inheritdoc/>
    public bool HasProfile => _pipe.HasProfile;

    /// <inheritdoc/>
    public ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate) =>
        _pipe.SolveSegment(segment, inletPressure, outletPressure, massFlowRate);

    /// <inheritdoc/>
    public double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale) =>
        _pipe.GetSegmentZeroFlowSlope(segment, inletPressure, outletPressure, pressureScale);

    /// <inheritdoc/>
    public double GetPointPressure(int point) => _pipe.GetPointPressure(point);

    /// <inheritdoc/>
    public double GetSegmentMassFlowRate(int segment) => _pipe.GetSegmentMassFlowRate(segment);

    /// <inheritdoc/>
    public void SetSteadyProfile(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates) =>
        _pipe.SetSteadyProfile(pointPressures, segmentMassFlowRates);

    /// <inheritdoc/>
    public void ClearProfile() => _pipe.ClearProfile();
}
