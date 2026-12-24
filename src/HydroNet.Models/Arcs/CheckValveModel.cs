using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Arcs;

/// <summary>Мгновенный обратный клапан: пропускает среду только от начала дуги к концу.</summary>
/// <remarks>
/// Открытый клапан — местное сопротивление с постоянным ξ, закрытый даёт точно 0 кг/с на обоих концах. Новый клапан
/// открыт. Положение выбирает решатель в стационарном расчёте и на каждом внутреннем шаге по времени; оно хранится в
/// модели и служит начальным для следующего расчёта. Масса диска, демпфер и время закрытия не учитываются.
/// </remarks>
public sealed class CheckValveModel : ArcModel, IHydraulicSolver, ICheckValveArc
{
    private readonly double _diameter;

    /// <summary>Создаёт открытый обратный клапан.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="diameter">Диаметр проходного сечения, м.</param>
    /// <param name="resistanceCoefficient">
    /// Положительный безразмерный коэффициент местного сопротивления ξ открытого клапана.
    /// </param>
    public CheckValveModel(long id, double diameter, double resistanceCoefficient)
        : base(id)
    {
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(resistanceCoefficient) && resistanceCoefficient > 0, nameof(resistanceCoefficient));

        _diameter = diameter;
        ResistanceCoefficient = resistanceCoefficient;
    }

    /// <summary>Безразмерный коэффициент местного сопротивления ξ открытого клапана.</summary>
    public double ResistanceCoefficient { get; }

    /// <summary>Показывает, что клапан закрыт по результату последнего расчёта.</summary>
    public bool IsClosed { get; private set; }

    void ICheckValveArc.SetClosed(bool closed) => IsClosed = closed;

    /// <summary>Вычисляет невязку перепада давления открытого клапана и её частные производные.</summary>
    /// <remarks>
    /// Закон тот же, что у <see cref="LocalResistanceModel"/>, в том числе при обратном расходе: он нужен только
    /// промежуточным итерациям, принятое решение обратного расхода не содержит.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Клапан закрыт (<see cref="IsClosed"/>): уравнения перепада давления у него нет.
    /// </exception>
    public ArcParameters SolveHydraulic()
    {
        if (IsClosed)
            throw new InvalidOperationException($"Обратный клапан {Id} закрыт: уравнения перепада давления нет.");

        return MassFlowLaws.Valve(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate,
            DensityAt(InletFlow.Pressure, OutletFlow.Pressure), _diameter, ResistanceCoefficient);
    }
}
