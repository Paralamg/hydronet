namespace HydroNet.Abstractions.Fluids;

/// <summary>Плотность и кинематическая вязкость среды с производными по давлению.</summary>
/// <param name="Density">Рабочая плотность и её производная.</param>
/// <param name="KinematicViscosity">Кинематическая вязкость, м²/с.</param>
/// <param name="KinematicViscosityPressureDerivative">
/// Производная вязкости по давлению при постоянной температуре, м²/(с·Па).
/// </param>
public readonly record struct FluidProperties(FluidDensity Density, double KinematicViscosity,
    double KinematicViscosityPressureDerivative);
