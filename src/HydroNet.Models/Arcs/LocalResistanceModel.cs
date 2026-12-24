using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Arcs;

/// <summary>Стационарная модель местного сопротивления с заданным коэффициентом ξ.</summary>
/// <remarks>Полностью закрыть её нельзя; для этого служит <see cref="ValveModel"/>.</remarks>
public sealed class LocalResistanceModel : ArcModel, IHydraulicSolver
{
    private readonly double _diameter;
    private double _resistanceCoefficient;

    /// <summary>Создаёт местное сопротивление с заданной геометрией и коэффициентом.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="diameter">Диаметр проходного сечения, м.</param>
    /// <param name="resistanceCoefficient">Положительный безразмерный коэффициент местного сопротивления ξ.</param>
    public LocalResistanceModel(long id, double diameter, double resistanceCoefficient)
        : base(id)
    {
        Guard.IsTrue(double.IsFinite(diameter) && diameter > 0, nameof(diameter));
        Guard.IsTrue(double.IsFinite(resistanceCoefficient) && resistanceCoefficient > 0, nameof(resistanceCoefficient));

        _diameter = diameter;
        _resistanceCoefficient = resistanceCoefficient;
    }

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

    /// <summary>Вычисляет невязку перепада давления и её частные производные.</summary>
    /// <remarks>
    /// Потери давления равны ξρv|v|/2 и сглажены около нулевого расхода: превышение над этой формулой не больше
    /// 0,01 Па, а производная невязки по расходу отрицательна при любом расходе. При перепаде меньше 0,01 Па расход
    /// поэтому заметно меньше квадратичного. Расход берётся из <see cref="ArcModel.InletFlow"/>.
    /// </remarks>
    public ArcParameters SolveHydraulic() =>
        MassFlowLaws.Valve(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate,
            DensityAt(InletFlow.Pressure, OutletFlow.Pressure), _diameter, _resistanceCoefficient);
}
