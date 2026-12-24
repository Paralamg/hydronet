using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Nodes;

namespace HydroNet.Models.Actions;

/// <summary>Задаёт состав и температуру подачи поставщика <see cref="ProducerModel"/>.</summary>
/// <remarks>
/// В нестационарном расчёте новая подача поступает в сеть только при включённом переносе партий
/// (<c>WaveOptions.EnableBatchTracking</c>, по умолчанию включён). Без него трубы сохраняют состав и температуру,
/// заданные при инициализации решателя, и действие на шаги не влияет.
/// </remarks>
/// <param name="NodeId">Идентификатор узла.</param>
/// <param name="Mixture">Массовый состав подачи.</param>
/// <param name="Temperature">Положительная абсолютная температура, К.</param>
public sealed record SetSupplyAction(long NodeId, IFluidMixture Mixture, double Temperature)
    : NodeAction<ProducerModel>(NodeId)
{
    /// <inheritdoc/>
    protected override INodeAction Apply(ProducerModel model)
    {
        // A producer always has a mixture: its factories and SetSupply reject null.
        var previous = this with { Mixture = model.Flow.Mixture!, Temperature = model.Flow.Temperature };
        model.SetSupply(Mixture, Temperature);
        return previous;
    }
}
