namespace HydroNet.Projects.Description;

/// <summary>Величина, заданная на границе.</summary>
public enum BoundaryQuantity
{
    /// <summary>Абсолютное давление, Па.</summary>
    AbsolutePressure,

    /// <summary>Массовый расход, кг/с.</summary>
    MassFlowRate,

    /// <summary>Объёмный расход при давлении и температуре узла, м³/с.</summary>
    WorkingVolumeFlowRate,

    /// <summary>Объёмный расход, приведённый к 20 °C и 101 325 Па, м³/с.</summary>
    StandardVolumeFlowRate
}
