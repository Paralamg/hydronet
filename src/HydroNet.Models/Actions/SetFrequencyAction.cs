using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт относительную частоту вращения насоса <see cref="PumpModel"/>.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="RelativeFrequency">
/// Положительное отношение частоты вращения к номинальной; меньше 0,01 — останов.
/// </param>
/// <remarks>Меняет частоту сразу, прерывает незавершённый ход и запускает остановленный насос.</remarks>
public sealed record SetFrequencyAction(long ArcId, double RelativeFrequency) : ArcAction<PumpModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(PumpModel model)
    {
        // The setter can express neither a stopped pump nor an unfinished ramp.
        IArcAction previous = model.IsChanging || model.IsClosed
            ? new RestorePumpAction(ArcId, model.Control)
            : this with { RelativeFrequency = model.RelativeFrequency };
        model.RelativeFrequency = RelativeFrequency;
        return previous;
    }
}
