using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Обратное действие: возвращает насосу частоту и незавершённый ход.</summary>
internal sealed record RestorePumpAction(long ArcId, PumpControl Control) : ArcAction<PumpModel>(ArcId)
{
    protected override IArcAction Apply(PumpModel model)
    {
        var previous = this with { Control = model.Control };
        model.Control = Control;
        return previous;
    }
}
