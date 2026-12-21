using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель задвижки с постоянным местным сопротивлением и режимом полного закрытия.</summary>
public sealed class ValveModel : IArcModel, IHydraulicSolver, IZeroFlowLinearization, IClosableArc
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

    /// <summary>Показывает, что задвижка полностью закрыта. По умолчанию открыта.</summary>
    /// <remarks>
    /// Можно менять между расчётами. Команда сама по себе не меняет состояния концов, а
    /// <see cref="ResistanceCoefficient"/> хранится независимо и действует после открытия. Закрытую задвижку
    /// решатель исключает из уравнений и записывает ей нулевой массовый расход на обоих концах.
    /// </remarks>
    public bool IsClosed { get; set; }

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public bool PreservesFluid => true;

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
    /// <exception cref="InvalidOperationException">
    /// Задвижка закрыта (<see cref="IsClosed"/>): уравнения перепада давления у неё нет.
    /// </exception>
    public ArcParameters SolveHydraulic()
    {
        if (IsClosed)
            throw new InvalidOperationException($"Задвижка {Id} закрыта: уравнения перепада давления нет.");

        return MassFlowLaws.Valve(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, MeanState,
            _diameter, _resistanceCoefficient);
    }
}
