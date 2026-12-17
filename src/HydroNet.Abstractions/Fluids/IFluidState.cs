namespace HydroNet.Abstractions.Fluids;

/// <summary>
/// Свойства среды при фиксированных составе, давлении и температуре.
/// При изменении условий создайте новое состояние через <see cref="IFluidPropertiesModel.CreateState"/>.
/// </summary>
public interface IFluidState
{
    /// <summary>Рабочая плотность, кг/м³.</summary>
    double Density { get; }

    /// <summary>Производная <see cref="Density"/> по давлению при постоянной температуре, кг/(м³·Па).</summary>
    double DensityPressureDerivative { get; }

    /// <summary>Кинематическая вязкость, м²/с.</summary>
    double KinematicViscosity { get; }

    /// <summary>Производная <see cref="KinematicViscosity"/> по давлению при постоянной температуре, м²/(с·Па).</summary>
    double KinematicViscosityPressureDerivative { get; }

    /// <summary>Динамическая вязкость, Па·с.</summary>
    double DynamicViscosity { get; }

    /// <summary>Удельная теплоёмкость, Дж/(кг·К).</summary>
    double HeatCapacity { get; }

    /// <summary>Удельная энтальпия относительно 293,15 К, Дж/кг.</summary>
    double SpecificEnthalpy { get; }

    /// <summary>Плотность при 101325 Па и 293,15 К, кг/м³.</summary>
    double StandardDensity { get; }
}
