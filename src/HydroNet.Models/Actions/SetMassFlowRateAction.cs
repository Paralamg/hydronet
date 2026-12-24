using HydroNet.Abstractions.Models;
using HydroNet.Models.Nodes;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт расход подачи поставщика или отбора потребителя.</summary>
/// <remarks>
/// Применимо к <see cref="ProducerModel"/> и <see cref="ConsumerModel"/> с границей
/// <see cref="NodeBorderType.MassFlowRate"/>. Тип границы действие не меняет.
/// </remarks>
/// <param name="NodeId">Идентификатор узла.</param>
/// <param name="MassFlowRate">Неотрицательная величина подачи или отбора, кг/с.</param>
public sealed record SetMassFlowRateAction(long NodeId, double MassFlowRate) : NodeAction<NodeModel>(NodeId)
{
    /// <inheritdoc/>
    protected override INodeAction Apply(NodeModel model) =>
        this with { MassFlowRate = model.ExchangeBoundary(NodeBorderType.MassFlowRate, MassFlowRate) };
}
