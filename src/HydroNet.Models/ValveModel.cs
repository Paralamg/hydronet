using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель открытой задвижки с постоянным местным сопротивлением.</summary>
/// <remarks>
/// Как в модели Южанина, скорость определяется приведённым объёмным расходом и площадью
/// проходного сечения. Для этой модели рабочая плотность равна приведённой.
/// </remarks>
public sealed class ValveModel : IArcModel, IHydraulicSolver, IZeroFlowLinearization
{
    private readonly double _area;
    private readonly double _pressureLossFactor;

    /// <summary>Создаёт открытую задвижку с заданной геометрией и коэффициентом сопротивления.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="diameter">Диаметр проходного сечения, м.</param>
    /// <param name="resistanceCoefficient">Положительный безразмерный коэффициент местного сопротивления ξ.</param>
    /// <param name="density">Плотность жидкости, кг/м³.</param>
    public ValveModel(long id, double diameter, double resistanceCoefficient, double density)
    {
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(resistanceCoefficient) && resistanceCoefficient > 0, nameof(resistanceCoefficient));
        Guard.IsTrue(double.IsFinite(density) && density > 0, nameof(density));

        Id = id;
        _area = Math.PI * diameter * diameter / 4.0;
        _pressureLossFactor = resistanceCoefficient * density / 2.0;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public HydraulicFlow InletFlow { get; set; }

    /// <inheritdoc/>
    public HydraulicFlow OutletFlow { get; set; }

    // Для потерь K·v|v| секущая проходит через начало и точку |v| = √(Δp/K).
    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale) =>
        -Math.Sqrt(_pressureLossFactor) * Math.Sqrt(pressureScale) / _area;

    /// <summary>Вычисляет невязку перепада давления и её частные производные.</summary>
    /// <remarks>
    /// Потери давления равны ξρv|v|/2. Расход берётся из <see cref="InletFlow"/>.
    /// При нулевом расходе производная невязки по расходу равна нулю.
    /// </remarks>
    public ArcParameters SolveHydraulic()
    {
        var velocity = InletFlow.StandardVolumetricFlowRate / _area;
        var pressureLoss = _pressureLossFactor * velocity * Math.Abs(velocity);
        var pressureLossDerivative = 2.0 * _pressureLossFactor * Math.Abs(velocity) / _area;
        var residual = InletFlow.Pressure - OutletFlow.Pressure - pressureLoss;

        return new ArcParameters(residual, 1.0, -1.0, -pressureLossDerivative);
    }
}
