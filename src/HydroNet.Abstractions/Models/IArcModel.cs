namespace HydroNet.Abstractions.Models;

/// <summary>Расчётная модель ориентированной дуги сети.</summary>
public interface IArcModel : IComputationalModel
{
    /// <summary>Текущее расчётное состояние в начале дуги.</summary>
    HydraulicFlow InletFlow { get; set; }

    /// <summary>Текущее расчётное состояние в конце дуги.</summary>
    HydraulicFlow OutletFlow { get; set; }
}
