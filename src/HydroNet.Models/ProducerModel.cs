using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models;

/// <summary>Поставщик с заданным давлением или приведённым объёмным расходом подачи.</summary>
public sealed class ProducerModel : INodeModel
{
    private ProducerModel(long id, NodeBorderType borderType, HydraulicFlow flow)
    {
        Id = id;
        BorderType = borderType;
        Flow = flow;
        CalcFlow = flow;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public NodeBorderType BorderType { get; }

    /// <inheritdoc/>
    public HydraulicFlow Flow { get; }

    /// <inheritdoc/>
    public HydraulicFlow CalcFlow { get; set; }

    /// <summary>Создаёт поставщика с заданным давлением. Внешний расход определяется балансом сети.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="pressure">Положительное абсолютное давление, Па.</param>
    public static ProducerModel FromPressure(long id, double pressure)
    {
        Guard.IsTrue(double.IsFinite(pressure) && pressure > 0, nameof(pressure));
        return new ProducerModel(id, NodeBorderType.Pressure, new HydraulicFlow(pressure, 0));
    }

    /// <summary>Создаёт поставщика с заданным расходом подачи.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="flowRate">Неотрицательный приведённый объёмный расход подачи в сеть, м³/с.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public static ProducerModel FromFlowRate(long id, double flowRate, double initialPressure = 0)
    {
        Guard.IsTrue(double.IsFinite(flowRate) && flowRate >= 0, nameof(flowRate));
        Guard.IsTrue(double.IsFinite(initialPressure) && initialPressure >= 0, nameof(initialPressure));
        return new ProducerModel(id, NodeBorderType.StandardVolumetricFlowRate,
            new HydraulicFlow(initialPressure, flowRate));
    }
}
