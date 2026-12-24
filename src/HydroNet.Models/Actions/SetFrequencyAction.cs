using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт относительную частоту вращения насоса <see cref="PumpModel"/>.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="RelativeFrequency">Положительное отношение частоты вращения к номинальной.</param>
public sealed record SetFrequencyAction(long ArcId, double RelativeFrequency) : ArcAction<PumpModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(PumpModel model)
    {
        var previous = this with { RelativeFrequency = model.RelativeFrequency };
        model.RelativeFrequency = RelativeFrequency;
        return previous;
    }
}
