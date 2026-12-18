using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель открытой задвижки с постоянным местным сопротивлением.</summary>
public sealed class ValveModel : IArcModel, IHydraulicSolver, IZeroFlowLinearization
{
    private readonly double _area;
    private readonly double _diameter;
    private double _resistanceCoefficient;

    /// <summary>Создаёт открытую задвижку с заданной геометрией и коэффициентом сопротивления.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="diameter">Диаметр проходного сечения, м.</param>
    /// <param name="resistanceCoefficient">Положительный безразмерный коэффициент местного сопротивления ξ.</param>
    public ValveModel(long id, double diameter, double resistanceCoefficient)
    {
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(resistanceCoefficient) && resistanceCoefficient > 0, nameof(resistanceCoefficient));

        Id = id;
        _area = Math.PI * diameter * diameter / 4.0;
        _diameter = diameter;
        _resistanceCoefficient = resistanceCoefficient;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <summary>Положительный безразмерный коэффициент местного сопротивления ξ. Можно менять между расчётами.</summary>
    public double ResistanceCoefficient
    {
        get => _resistanceCoefficient;
        set
        {
            Guard.IsTrue(double.IsFinite(value) && value > 0, nameof(value));
            _resistanceCoefficient = value;
        }
    }

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    private IFluidState MeanState => InletFlow.StateAt(InletFlow.Pressure * 0.5 + OutletFlow.Pressure * 0.5);

    // Для потерь K·v|v| секущая проходит через начало и точку |v| = √(Δp/K).
    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale) =>
        -Math.Sqrt(_resistanceCoefficient / (2 * MeanState.Density)) * Math.Sqrt(pressureScale) / _area;

    /// <summary>Вычисляет невязку перепада давления и её частные производные.</summary>
    /// <remarks>
    /// Потери давления равны ξρv|v|/2. Расход берётся из <see cref="InletFlow"/>.
    /// При нулевом расходе производная невязки по расходу равна нулю.
    /// </remarks>
    public ArcParameters SolveHydraulic() =>
        MassFlowLaws.Valve(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, MeanState,
            _diameter, _resistanceCoefficient);
}
