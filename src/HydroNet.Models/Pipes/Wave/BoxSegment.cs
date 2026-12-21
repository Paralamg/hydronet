using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Pipes.Wave;

/// <summary>
/// Линейное уравнение сегмента в новых значениях концов:
/// <c>InletPressure·p₁′ + InletFlow·m₁′ + OutletPressure·p₂′ + OutletFlow·m₂′ = Rhs</c>.
/// </summary>
internal readonly record struct BoxRow(double InletPressure, double InletFlow, double OutletPressure,
    double OutletFlow, double Rhs);

/// <summary>
/// Сегмент схемы Прейсмана (θ = 0,5) в переменных давление — массовый расход с замороженными свойствами среды,
/// постоянной скоростью волны и источником трения и силы тяжести в форме <see cref="MassFlowLaws.Pipe"/>.
/// </summary>
/// <remarks>
/// Неразрывность (кг/с): A·L/(2c²Δt)·(p₁′ + p₂′ − p₁ − p₂) + θ(m₂′ − m₁′) + (1 − θ)(m₂ − m₁) = 0 — масса сегмента
/// A·L·p̄/c² меняется ровно на приток за шаг. Импульс (Па): L/(2AΔt)·(m₁′ + m₂′ − m₁ − m₂) + θ(p₂′ − p₁′) +
/// (1 − θ)(p₂ − p₁) = θ·F̄′ + (1 − θ)·F̄, где F(m) — невязка закона трубы при нулевом перепаде (минус потери на
/// трение и подъём), F̄ — среднее по концам, а новое значение F разложено около расхода принятого слоя (В4).
/// Равновесие: p₂ − p₁ = F(m) при постоянном m — то же, что у ячейки МХ2. Затраты O(1).
/// </remarks>
internal sealed class BoxSegment
{
    private const double Theta = 0.5;

    private readonly double _length, _area, _waveSpeed, _diameter, _roughness, _heightDifference, _multiplier;
    private readonly IFluidState _state;

    /// <param name="length">Длина сегмента L, м.</param>
    /// <param name="area">Площадь сечения A, м².</param>
    /// <param name="waveSpeed">Скорость волны c, м/с.</param>
    /// <param name="frozenState">Замороженное состояние среды сегмента.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="roughness">Эквивалентная шероховатость, м.</param>
    /// <param name="heightDifference">Высота конца минус высота начала, м.</param>
    /// <param name="resistanceMultiplier">Множитель гидравлического сопротивления.</param>
    public BoxSegment(double length, double area, double waveSpeed, IFluidState frozenState, double diameter,
        double roughness, double heightDifference, double resistanceMultiplier)
    {
        _length = length;
        _area = area;
        _waveSpeed = waveSpeed;
        _state = frozenState;
        _diameter = diameter;
        _roughness = roughness;
        _heightDifference = heightDifference;
        _multiplier = resistanceMultiplier;
    }

    /// <summary>Длина сегмента, м.</summary>
    public double Length => _length;

    /// <summary>Стационарный закон сегмента с замороженными свойствами: равновесие схемы при dp = −f(G).</summary>
    public ArcParameters SteadyLaw(double dp, double flow) =>
        MassFlowLaws.FrozenPipe(dp, flow, _state, _diameter, _length, _roughness, _heightDifference, _multiplier);

    /// <summary>Наклон стационарного закона около нулевого расхода, Па·с/кг.</summary>
    public double ZeroFlowSlope(double pressureScale) =>
        PipeModel.ZeroFlowSlope(_state, pressureScale, _diameter, _area, _length, _multiplier);

    /// <summary>Невязка закона трубы сегмента при нулевом перепаде и её производная по расходу.</summary>
    public (double Value, double Slope) Source(double flow)
    {
        var law = MassFlowLaws.Pipe(0, flow, _state, _diameter, _length, _roughness, _heightDifference, _multiplier);
        return (law.Factor, law.FlowRateDerivative);
    }

    /// <summary>Возвращает уравнения неразрывности и импульса шага Δt по принятому слою.</summary>
    /// <param name="timeStep">Шаг Δt, с.</param>
    /// <param name="p1">Принятое давление в начале, Па.</param>
    /// <param name="m1">Принятый расход в начале, кг/с.</param>
    /// <param name="p2">Принятое давление в конце, Па.</param>
    /// <param name="m2">Принятый расход в конце, кг/с.</param>
    public (BoxRow Continuity, BoxRow Momentum) Equations(double timeStep, double p1, double m1, double p2, double m2)
    {
        var storage = _area * _length / (2 * _waveSpeed * _waveSpeed * timeStep);
        var continuity = new BoxRow(storage, -Theta, storage, Theta,
            storage * (p1 + p2) - (1 - Theta) * (m2 - m1));

        var inertia = _length / (2 * _area * timeStep);
        var (f1, d1) = Source(m1);
        var (f2, d2) = Source(m2);
        var momentum = new BoxRow(-Theta, inertia - 0.5 * Theta * d1, Theta, inertia - 0.5 * Theta * d2,
            inertia * (m1 + m2) - (1 - Theta) * (p2 - p1) + 0.5 * (f1 + f2) - 0.5 * Theta * (d1 * m1 + d2 * m2));
        return (continuity, momentum);
    }
}
