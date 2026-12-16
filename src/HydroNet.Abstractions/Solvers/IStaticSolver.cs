using HydroNet.Abstractions.Models;

namespace HydroNet.Abstractions.Solvers;

/// <summary>Возможность вычислить стационарное уравнение для <see cref="IArcModel"/>.</summary>
public interface IStaticSolver
{
    /// <summary>
    /// Вычисляет <see cref="ArcParameters"/> по текущим давлениям на концах дуги
    /// и общему <see cref="HydraulicFlow.StandardVolumetricFlowRate"/>,
    /// положительному от начала к концу.
    /// </summary>
    /// <remarks>
    /// Для стационарного расчёта решатель передаёт одинаковый приведённый объёмный расход
    /// через <see cref="IArcModel.InletFlow"/> и <see cref="IArcModel.OutletFlow"/>.
    /// Метод сохраняет текущее состояние дуги.
    /// </remarks>
    ArcParameters SolveStatic();
}
