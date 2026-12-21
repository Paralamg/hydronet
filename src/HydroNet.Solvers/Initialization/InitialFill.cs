using HydroNet.Abstractions.Fluids;

namespace HydroNet.Solvers.Initialization;

/// <summary>Общее начальное заполнение сети, вычисленное по условиям подачи.</summary>
/// <param name="Mixture">Неизменяемый массовый состав.</param>
/// <param name="Temperature">Температура, К.</param>
public sealed record InitialFill(IFluidMixture Mixture, double Temperature);
