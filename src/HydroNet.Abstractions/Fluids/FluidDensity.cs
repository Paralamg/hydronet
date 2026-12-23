namespace HydroNet.Abstractions.Fluids;

/// <summary>Рабочая плотность среды и её производная по давлению.</summary>
/// <param name="Value">Плотность, кг/м³.</param>
/// <param name="PressureDerivative">Производная плотности по давлению при постоянной температуре, кг/(м³·Па).</param>
public readonly record struct FluidDensity(double Value, double PressureDerivative);
