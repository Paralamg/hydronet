namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Линеаризация уравнения дуги для шага МГГ в окрестности нулевого расхода.</summary>
/// <remarks>Невязка и точные производные по-прежнему вычисляются методом <see cref="IHydraulicSolver.SolveHydraulic"/>.</remarks>
public interface IZeroFlowLinearization
{
    /// <summary>Возвращает наклон секущей невязки по массовому расходу, Па·с/кг.</summary>
    /// <param name="pressureScale">Положительный характерный перепад давления для выбора секущей, Па.</param>
    /// <returns>Конечный ненулевой наклон для расхода, положительного от начала к концу дуги.</returns>
    double GetZeroFlowSlope(double pressureScale);
}
