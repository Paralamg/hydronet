using HydroNet.Abstractions.Models;
using HydroNet.Models.Nodes;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт граничное давление поставщика или потребителя.</summary>
/// <remarks>
/// Применимо к <see cref="ProducerModel"/> и <see cref="ConsumerModel"/> с границей
/// <see cref="NodeBorderType.Pressure"/>. Тип границы действие не меняет.
/// </remarks>
/// <param name="NodeId">Идентификатор узла.</param>
/// <param name="Pressure">Положительное абсолютное давление, Па.</param>
public sealed record SetPressureAction(long NodeId, double Pressure) : NodeAction<NodeModel>(NodeId)
{
    /// <inheritdoc/>
    protected override INodeAction Apply(NodeModel model) =>
        this with { Pressure = model.ExchangeBoundary(NodeBorderType.Pressure, Pressure) };
}
