using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель одной секции трубы постоянного диаметра для несжимаемой жидкости.</summary>
/// <remarks>
/// Как в модели Южанина, скорость определяется делением приведённого объёмного расхода на площадь сечения.
/// Для этой модели рабочая плотность равна приведённой. Плотность и вязкость постоянны по секции.
/// </remarks>
public sealed class PipeModel : IArcModel, IHydraulicSolver, IZeroFlowLinearization
{
    private const double Gravity = 9.81;
    private readonly double _diameter;
    private readonly double _area;
    private readonly double _relativeRoughness;
    private readonly double _kinematicViscosity;
    private readonly double _frictionScale;
    private readonly double _hydrostaticPressureDrop;

    /// <summary>Создаёт секцию трубы с законом сопротивления Исаева и переходом Данлопа.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="length">Длина секции, м.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="equivalentRoughness">Эквивалентная шероховатость, м.</param>
    /// <param name="elevationDifference">Отметка конца минус отметка начала, м.</param>
    /// <param name="density">Плотность жидкости, кг/м³.</param>
    /// <param name="kinematicViscosity">Кинематическая вязкость, м²/с.</param>
    /// <param name="resistanceMultiplier">Безразмерный множитель коэффициента сопротивления.</param>
    public PipeModel(long id, double length, double diameter, double equivalentRoughness,
        double elevationDifference, double density, double kinematicViscosity, double resistanceMultiplier = 1.0)
    {
        Guard.IsTrue(double.IsFinite(length) && length > 0, nameof(length));
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(equivalentRoughness) && equivalentRoughness >= 0, nameof(equivalentRoughness));
        Guard.IsTrue(double.IsFinite(elevationDifference), nameof(elevationDifference));
        Guard.IsTrue(double.IsFinite(density) && density > 0, nameof(density));
        Guard.IsTrue(double.IsFinite(kinematicViscosity) && kinematicViscosity > 0, nameof(kinematicViscosity));
        Guard.IsTrue(double.IsFinite(resistanceMultiplier) && resistanceMultiplier > 0, nameof(resistanceMultiplier));

        Id = id;
        _diameter = diameter;
        _area = Math.PI * diameter * diameter / 4.0;
        _relativeRoughness = equivalentRoughness / diameter;
        _kinematicViscosity = kinematicViscosity;
        _frictionScale = density * length * resistanceMultiplier / (2.0 * diameter);
        _hydrostaticPressureDrop = density * Gravity * elevationDifference;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public HydraulicFlow InletFlow { get; set; }

    /// <inheritdoc/>
    public HydraulicFlow OutletFlow { get; set; }

    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale)
    {
        // При |Re| < 1 берём секущую квадратичного участка, выше — наклон ламинарной ветви.
        var factor = 64.0 * _frictionScale;
        var velocity = Math.Min(Math.Sqrt(pressureScale / factor), _kinematicViscosity / _diameter);
        return -factor * velocity / _area;
    }

    /// <summary>Вычисляет невязку перепада давления и аналитические производные.</summary>
    /// <remarks>
    /// Расход берётся из <see cref="InletFlow"/>. Стационарный решатель задаёт одинаковые расходы
    /// на обоих концах. При нулевом расходе производная по расходу равна нулю.
    /// В точке |Re| = 1 используется производная со стороны больших |Re|.
    /// </remarks>
    public ArcParameters SolveHydraulic()
    {
        var velocity = InletFlow.StandardVolumetricFlowRate / _area;
        var reynolds = Math.Abs(velocity) * _diameter / _kinematicViscosity;
        var (lambda, lambdaDerivative) = PipeHydraulicResistance.Evaluate(reynolds, _relativeRoughness);

        var frictionPressureDrop = _frictionScale * lambda * velocity * Math.Abs(velocity);
        var frictionDerivative = _frictionScale * Math.Abs(velocity) / _area
                                 * (2.0 * lambda + reynolds * lambdaDerivative);
        var residual = InletFlow.Pressure - OutletFlow.Pressure - _hydrostaticPressureDrop - frictionPressureDrop;

        return new ArcParameters(residual, 1.0, -1.0, -frictionDerivative);
    }
}
