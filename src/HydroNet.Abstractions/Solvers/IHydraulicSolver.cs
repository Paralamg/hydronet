using HydroNet.Abstractions.Models;

namespace HydroNet.Abstractions.Solvers;

/// <summary>Возможность вычислить стационарное гидравлическое уравнение для <see cref="IArcModel"/>.</summary>
public interface IHydraulicSolver
{
    /// <summary>
    /// Вычисляет <see cref="ArcParameters"/> по текущим абсолютным давлениям на концах дуги, Па,
    /// и общему <see cref="HydraulicFlow.StandardVolumetricFlowRate"/>, м³/с,
    /// положительному от начала к концу.
    /// </summary>
    /// <remarks>
    /// Для стационарного расчёта решатель передаёт одинаковый приведённый объёмный расход
    /// через <see cref="IArcModel.InletFlow"/> и <see cref="IArcModel.OutletFlow"/>.
    /// Метод сохраняет текущее состояние дуги.
    /// </remarks>
    ArcParameters SolveHydraulic();
}
