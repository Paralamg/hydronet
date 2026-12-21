using HydroNet.Abstractions.Transport;


namespace HydroNet.Abstractions.Models;

/// <summary>Расчётная модель ориентированной дуги сети.</summary>
/// <remarks>
/// На обоих концах массовый расход в кг/с положителен от начала к концу.
/// При реверсе концы сохраняют геометрический порядок. У каждого конца свой кеш <see cref="Flow.State"/>.
/// </remarks>
public interface IArcModel : IComputationalModel, ITransportSolver
{
    /// <summary>Текущее расчётное состояние в начале дуги.</summary>
    Flow InletFlow { get; set; }

    /// <summary>Текущее расчётное состояние в конце дуги.</summary>
    Flow OutletFlow { get; set; }
}
