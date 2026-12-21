using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Solvers;

/// <summary>Порог активности расходов и допуск узлового баланса при стационарном переносе.</summary>
/// <param name="ZeroFlow">
/// Дуга или внешний поток не участвует в переносе при модуле расхода не больше порога, кг/с.
/// Нулевой порог исключает только нулевые расходы. В <see cref="StaticSolver"/> без явного
/// <see cref="StaticOptions.Transport"/> порог равен <see cref="HydraulicOptions.FlowRateAccuracy"/>.
/// </param>
/// <param name="BalanceTolerance">
/// Абсолютный допуск узловой невязки и исключённого проходящего расхода узла, кг/с. Проходящий расход
/// равен большей из сумм исключённых притоков и оттоков, включая внешний поток.
/// При совместном расчёте задаётся из <see cref="HydraulicOptions.FlowRateAccuracy"/>.
/// </param>
public sealed record TransportOptions(double ZeroFlow = 0, double BalanceTolerance = 1e-8);
