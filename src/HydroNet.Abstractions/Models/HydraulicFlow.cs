namespace HydroNet.Abstractions.Models;

/// <summary>Давление и приведённый объёмный расход в узле или на конце дуги.</summary>
/// <param name="Pressure">Абсолютное давление, Па.</param>
/// <param name="StandardVolumetricFlowRate">
/// Объёмный расход, приведённый к единым для сети стандартным условиям, м³/с.
/// В узле положительный расход означает подачу в сеть.
/// На обоих концах дуги положительное направление идёт от начала к концу.
/// </param>
/// <remarks>
/// На первом этапе приведённая плотность одинакова во всей сети,
/// поэтому баланс приведённых объёмных расходов эквивалентен балансу массы.
/// </remarks>
public readonly record struct HydraulicFlow(double Pressure, double StandardVolumetricFlowRate);
