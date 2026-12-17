using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель одной секции трубы постоянного диаметра.</summary>
/// <remarks>Свойства среды вычисляются при среднем абсолютном давлении концов.</remarks>
public sealed class PipeModel : IArcModel, IHydraulicSolver, IZeroFlowLinearization
{
    private readonly double _diameter;
    private readonly double _area;
    private readonly double _length;
    private readonly double _roughness;
    private readonly double _elevationDifference;
    private readonly double _resistanceMultiplier;

    /// <summary>Создаёт секцию трубы с законом сопротивления Исаева и переходом Данлопа.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="length">Длина секции, м.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="equivalentRoughness">Эквивалентная шероховатость, м.</param>
    /// <param name="elevationDifference">Отметка конца минус отметка начала, м.</param>
    /// <param name="resistanceMultiplier">Безразмерный множитель коэффициента сопротивления.</param>
    public PipeModel(long id, double length, double diameter, double equivalentRoughness,
        double elevationDifference, double resistanceMultiplier = 1.0)
    {
        Guard.IsTrue(double.IsFinite(length) && length > 0, nameof(length));
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(equivalentRoughness) && equivalentRoughness >= 0, nameof(equivalentRoughness));
        Guard.IsTrue(double.IsFinite(elevationDifference), nameof(elevationDifference));
        Guard.IsTrue(double.IsFinite(resistanceMultiplier) && resistanceMultiplier > 0, nameof(resistanceMultiplier));

        Id = id;
        _diameter = diameter;
        _area = Math.PI * diameter * diameter / 4.0;
        _length = length;
        _roughness = equivalentRoughness;
        _elevationDifference = elevationDifference;
        _resistanceMultiplier = resistanceMultiplier;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    private IFluidState MeanState => InletFlow.StateAt(InletFlow.Pressure * 0.5 + OutletFlow.Pressure * 0.5);

    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale)
    {
        // При |Re| < 1 берём секущую квадратичного участка, выше — наклон ламинарной ветви.
        var state = MeanState;
        var factor = 64 * state.Density * _length * _resistanceMultiplier / (2 * _diameter);
        var velocity = Math.Min(Math.Sqrt(pressureScale / factor), state.KinematicViscosity / _diameter);
        return -factor * velocity / (_area * state.Density);
    }

    /// <summary>Вычисляет невязку перепада давления и аналитические производные.</summary>
    /// <remarks>
    /// Расход берётся из <see cref="InletFlow"/>. Стационарный решатель задаёт одинаковые расходы
    /// на обоих концах. При нулевом расходе производная по расходу равна нулю.
    /// В точке |Re| = 1 используется производная со стороны больших |Re|.
    /// </remarks>
    public ArcParameters SolveHydraulic() =>
        MassFlowLaws.Pipe(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, MeanState,
            _diameter, _length, _roughness, _elevationDifference, _resistanceMultiplier);
}
