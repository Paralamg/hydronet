using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models;

/// <summary>Потребитель с заданным давлением или массовым расходом отбора.</summary>
public sealed class ConsumerModel : INodeModel
{
    private ConsumerModel(long id, NodeBorderType borderType, Flow flow)
    {
        Id = id;
        BorderType = borderType;
        Flow = flow;
        CalcFlow = flow;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public bool IsProducer => false;

    /// <inheritdoc/>
    public NodeBorderType BorderType { get; }

    /// <inheritdoc/>
    public Flow Flow { get; }

    /// <inheritdoc/>
    public Flow CalcFlow { get; set => field = value.Copy(); }

    /// <summary>Создаёт потребителя с заданным давлением. Внешний расход определяется балансом сети.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="pressure">Положительное абсолютное давление, Па.</param>
    public static ConsumerModel FromPressure(long id, double pressure)
    {
        Guard.IsTrue(double.IsFinite(pressure) && pressure > 0, nameof(pressure));
        return new ConsumerModel(id, NodeBorderType.Pressure, new Flow(pressure, 0));
    }

    /// <summary>Создаёт потребителя с заданным отбором.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="massFlowRate">Неотрицательная величина массового отбора, кг/с. В балансе ей соответствует отрицательный расход.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public static ConsumerModel FromMassFlowRate(long id, double massFlowRate, double initialPressure = 0)
    {
        Guard.IsTrue(double.IsFinite(massFlowRate) && massFlowRate >= 0, nameof(massFlowRate));
        Guard.IsTrue(double.IsFinite(initialPressure) && initialPressure >= 0, nameof(initialPressure));
        return new ConsumerModel(id, NodeBorderType.MassFlowRate,
            new Flow(initialPressure, -massFlowRate));
    }
}
