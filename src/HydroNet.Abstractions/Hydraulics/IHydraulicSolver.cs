using HydroNet.Abstractions.Models;

namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Возможность вычислить стационарное гидравлическое уравнение для <see cref="IArcModel"/>.</summary>
public interface IHydraulicSolver
{
    /// <summary>
    /// Вычисляет <see cref="ArcParameters"/> по текущим абсолютным давлениям на концах дуги, Па,
    /// и общему <see cref="Flow.MassFlowRate"/>, кг/с,
    /// положительному от начала к концу.
    /// </summary>
    /// <remarks>
    /// Для стационарного расчёта решатель передаёт одинаковый массовый расход
    /// через <see cref="IArcModel.InletFlow"/> и <see cref="IArcModel.OutletFlow"/>.
    /// Метод сохраняет текущее состояние дуги.
    /// </remarks>
    ArcParameters SolveHydraulic();
}
