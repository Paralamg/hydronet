namespace HydroNet.Abstractions.Solvers;

/// <summary>Линеаризация уравнения дуги для шага МГГ в окрестности нулевого расхода.</summary>
/// <remarks>Невязка и точные производные по-прежнему вычисляются методом <see cref="IHydraulicSolver.SolveHydraulic"/>.</remarks>
public interface IZeroFlowLinearization
{
    /// <summary>Возвращает наклон секущей невязки по приведённому объёмному расходу, Па·с/м³.</summary>
    /// <param name="pressureScale">Положительный характерный перепад давления для выбора секущей, Па.</param>
    /// <returns>Конечный ненулевой наклон для расхода, положительного от начала к концу дуги.</returns>
    double GetZeroFlowSlope(double pressureScale);
}
