using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт коэффициент местного сопротивления <see cref="LocalResistanceModel"/>.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="ResistanceCoefficient">Положительный безразмерный коэффициент ξ.</param>
public sealed record SetResistanceAction(long ArcId, double ResistanceCoefficient) : ArcAction<LocalResistanceModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(LocalResistanceModel model)
    {
        var previous = this with { ResistanceCoefficient = model.ResistanceCoefficient };
        model.ResistanceCoefficient = ResistanceCoefficient;
        return previous;
    }
}
