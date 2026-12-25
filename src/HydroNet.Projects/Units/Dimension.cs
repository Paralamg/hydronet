namespace HydroNet.Projects.Units;

/// <summary>Размерность величины, которую принимает <see cref="UnitParser"/>. В скобках — единица СИ результата.</summary>
public enum Dimension
{
    /// <summary>Давление (Па). Вид давления, избыточное или абсолютное, единица не определяет.</summary>
    Pressure,

    /// <summary>Длина (м).</summary>
    Length,

    /// <summary>Объёмный расход (м³/с).</summary>
    VolumeFlowRate,

    /// <summary>Массовый расход (кг/с).</summary>
    MassFlowRate,

    /// <summary>Температура (К).</summary>
    Temperature,

    /// <summary>Кинематическая вязкость (м²/с).</summary>
    KinematicViscosity,

    /// <summary>Плотность (кг/м³).</summary>
    Density,

    /// <summary>Удельная теплоёмкость (Дж/(кг·К)).</summary>
    HeatCapacity,

    /// <summary>Доля (безразмерная).</summary>
    Fraction
}
