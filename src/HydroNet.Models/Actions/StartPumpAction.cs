using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;

namespace HydroNet.Models.Actions;

/// <summary>Запускает насос <see cref="PumpModel"/>, линейно меняя частоту от текущей до заданной.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="Duration">Неотрицательная длительность пуска, с; 0 — сразу.</param>
/// <param name="RelativeFrequency">Конечное отношение частоты вращения к номинальной, не меньше 0,01.</param>
/// <remarks>Прерывает незавершённый ход. Обратное действие восстанавливает частоту вместе с прежним ходом.</remarks>
public sealed record StartPumpAction(long ArcId, double Duration, double RelativeFrequency = 1)
    : ArcAction<PumpModel>(ArcId)
{
    /// <inheritdoc/>
    protected override IArcAction Apply(PumpModel model)
    {
        var previous = new RestorePumpAction(ArcId, model.Control);
        model.Start(Duration, RelativeFrequency);
        return previous;
    }
}
