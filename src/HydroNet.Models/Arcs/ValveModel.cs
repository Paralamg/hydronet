using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Arcs;

/// <summary>Стационарная модель задвижки, сопротивление которой определяется степенью открытия.</summary>
/// <remarks>
/// ξ = ξ₀ + (1/(ε·n) − 1)², где ξ₀ — сопротивление полностью открытой задвижки, n — доля открытого сечения круглой
/// трубы при подъёме затвора на h, ε = 0,57 + 0,043/(1,1 − n) — сжатие струи по Альтшулю. Для постоянного или
/// произвольно заданного ξ служит <see cref="LocalResistanceModel"/>.
/// </remarks>
public sealed class ValveModel : ArcModel, IHydraulicSolver, IClosableArc
{
    // A ramp of floating-point decrements ends near 1e-16 instead of zero. Such an opening passes no noticeable flow,
    // but its resistance of about 1e32 keeps the nodal solver from converging.
    private const double MinOpening = 1e-9;

    private readonly double _diameter;
    private readonly double _openResistanceCoefficient;
    private double _opening = 1;

    /// <summary>Создаёт полностью открытую задвижку.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="diameter">Диаметр проходного сечения, м.</param>
    /// <param name="openResistanceCoefficient">
    /// Положительный безразмерный коэффициент местного сопротивления ξ₀ полностью открытой задвижки.
    /// </param>
    public ValveModel(long id, double diameter, double openResistanceCoefficient = 0.05)
        : base(id)
    {
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(openResistanceCoefficient) && openResistanceCoefficient > 0,
            nameof(openResistanceCoefficient));

        _diameter = diameter;
        _openResistanceCoefficient = openResistanceCoefficient;
        ResistanceCoefficient = openResistanceCoefficient;
    }

    /// <summary>Степень открытия h/d от 0 (полностью закрыта) до 1 (полностью открыта, по умолчанию).</summary>
    /// <remarks>
    /// Можно менять между расчётами; состояния концов при этом не меняются. Закрытую задвижку решатель исключает из
    /// уравнений и записывает ей нулевой массовый расход на обоих концах. Значение меньше 1e-9 считается полным
    /// закрытием и сохраняется как 0, поэтому ход, накопленный дробными шагами, заканчивается закрытием.
    /// </remarks>
    /// <exception cref="ArgumentException">Значение вне отрезка [0; 1]. Прежнее открытие сохраняется.</exception>
    public double Opening
    {
        get => _opening;
        set
        {
            Guard.IsTrue(value is >= 0 and <= 1, nameof(value));
            _opening = value < MinOpening ? 0 : value;
            ResistanceCoefficient = _opening == 0
                ? double.PositiveInfinity
                : GateValveLaw.Resistance(_opening, _openResistanceCoefficient);
        }
    }

    /// <summary>Показывает, что задвижка полностью закрыта: <see cref="Opening"/> равно нулю.</summary>
    public bool IsClosed => _opening == 0;

    /// <summary>
    /// Безразмерный коэффициент местного сопротивления ξ при текущем открытии, отнесённый к скорости в трубе.
    /// У закрытой задвижки равен <see cref="double.PositiveInfinity"/>.
    /// </summary>
    public double ResistanceCoefficient { get; private set; }

    /// <summary>Вычисляет невязку перепада давления и её частные производные.</summary>
    /// <remarks>
    /// Потери давления равны ξρv|v|/2 и сглажены около нулевого расхода: превышение над этой формулой не больше
    /// 0,01 Па, а производная невязки по расходу отрицательна при любом расходе. При перепаде меньше 0,01 Па расход
    /// поэтому заметно меньше квадратичного. Расход берётся из <see cref="ArcModel.InletFlow"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Задвижка закрыта (<see cref="IsClosed"/>): уравнения перепада давления у неё нет.
    /// </exception>
    public ArcParameters SolveHydraulic()
    {
        if (IsClosed)
            throw new InvalidOperationException($"Задвижка {Id} закрыта: уравнения перепада давления нет.");

        return MassFlowLaws.Valve(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate,
            DensityAt(InletFlow.Pressure, OutletFlow.Pressure), _diameter, ResistanceCoefficient);
    }
}
