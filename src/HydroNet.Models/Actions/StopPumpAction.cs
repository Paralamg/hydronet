using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Останавливает насос <see cref="PumpModel"/>, линейно снижая частоту от текущей до нуля.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="Duration">Неотрицательная длительность останова, с; 0 — сразу.</param>
/// <remarks>Прерывает незавершённый ход. Обратное действие восстанавливает частоту вместе с прежним ходом.</remarks>
public sealed record StopPumpAction(long ArcId, double Duration) : ArcAction<PumpModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(PumpModel model)
    {
        var previous = new RestorePumpAction(ArcId, model.Control);
        model.Stop(Duration);
        return previous;
    }
}
