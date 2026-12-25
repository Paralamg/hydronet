namespace HydroNet.Projects.Description;

/// <summary>Величина точки данных. В скобках — единица. Расходы относятся к дуге, остальное — к узлу.</summary>
public enum DataPointQuantity
{
    /// <summary>Избыточное давление (Па).</summary>
    GaugePressure,

    /// <summary>Абсолютное давление (Па).</summary>
    AbsolutePressure,

    /// <summary>Массовый расход (кг/с).</summary>
    MassFlowRate,

    /// <summary>Объёмный расход при давлении и температуре в начале дуги (м³/с).</summary>
    WorkingVolumeFlowRate,

    /// <summary>Объёмный расход, приведённый к 20 °C и 101 325 Па (м³/с).</summary>
    StandardVolumeFlowRate,

    /// <summary>Температура (К).</summary>
    Temperature,

    /// <summary>Плотность при рабочих условиях (кг/м³).</summary>
    Density,

    /// <summary>Кинематическая вязкость (м²/с).</summary>
    KinematicViscosity
}

internal static class DataPointQuantities
{
    public static bool IsFlow(this DataPointQuantity quantity) => quantity is DataPointQuantity.MassFlowRate
        or DataPointQuantity.WorkingVolumeFlowRate or DataPointQuantity.StandardVolumeFlowRate;
}
