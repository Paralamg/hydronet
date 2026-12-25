using HydroNet.Projects.Units;

namespace HydroNet.Projects.Description;

/// <summary>Величина, которую измеряет датчик. В скобках — единица СИ.</summary>
public enum SensorQuantity
{
    /// <summary>Избыточное давление (Па).</summary>
    GaugePressure,

    /// <summary>Абсолютное давление (Па).</summary>
    AbsolutePressure,

    /// <summary>Массовый расход (кг/с).</summary>
    MassFlowRate,

    /// <summary>Объёмный расход при рабочих давлении и температуре (м³/с).</summary>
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

internal static class SensorQuantities
{
    public static Dimension Dimension(this SensorQuantity quantity) => quantity switch
    {
        SensorQuantity.GaugePressure or SensorQuantity.AbsolutePressure => Units.Dimension.Pressure,
        SensorQuantity.MassFlowRate => Units.Dimension.MassFlowRate,
        SensorQuantity.WorkingVolumeFlowRate or SensorQuantity.StandardVolumeFlowRate => Units.Dimension.VolumeFlowRate,
        SensorQuantity.Temperature => Units.Dimension.Temperature,
        SensorQuantity.Density => Units.Dimension.Density,
        SensorQuantity.KinematicViscosity => Units.Dimension.KinematicViscosity,
        _ => throw new ArgumentOutOfRangeException(nameof(quantity))
    };
}
