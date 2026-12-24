using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт степень открытия задвижки <see cref="ValveModel"/>.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="Opening">Степень открытия h/d от 0 до 1; 0 и значения меньше 1e-9 — полное закрытие.</param>
public sealed record SetOpeningAction(long ArcId, double Opening) : ArcAction<ValveModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(ValveModel model)
    {
        var previous = this with { Opening = model.Opening };
        model.Opening = Opening;
        return previous;
    }
}
