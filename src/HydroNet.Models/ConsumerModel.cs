using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models;

/// <summary>Потребитель с заданным давлением или приведённым объёмным расходом отбора.</summary>
public sealed class ConsumerModel : INodeModel
{
    private ConsumerModel(long id, NodeBorderType borderType, HydraulicFlow flow)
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

    /// <summary>Создаёт потребителя с заданным давлением. Внешний расход определяется балансом сети.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="pressure">Положительное абсолютное давление, Па.</param>
    public static ConsumerModel FromPressure(long id, double pressure)
    {
        Guard.IsTrue(double.IsFinite(pressure) && pressure > 0, nameof(pressure));
        return new ConsumerModel(id, NodeBorderType.Pressure, new HydraulicFlow(pressure, 0));
    }

    /// <summary>Создаёт потребителя с заданным отбором.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="flowRate">Неотрицательная величина приведённого объёмного отбора, м³/с. В балансе ей соответствует отрицательный расход.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public static ConsumerModel FromFlowRate(long id, double flowRate, double initialPressure = 0)
    {
        Guard.IsTrue(double.IsFinite(flowRate) && flowRate >= 0, nameof(flowRate));
        Guard.IsTrue(double.IsFinite(initialPressure) && initialPressure >= 0, nameof(initialPressure));
        return new ConsumerModel(id, NodeBorderType.StandardVolumetricFlowRate,
            new HydraulicFlow(initialPressure, -flowRate));
    }
}
