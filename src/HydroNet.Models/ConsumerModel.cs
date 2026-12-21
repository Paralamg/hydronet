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
    public bool PreservesFluid => true;

    /// <inheritdoc/>
    public bool IsProducer => false;

    /// <inheritdoc/>
    public NodeBorderType BorderType { get; }

    /// <inheritdoc/>
    public Flow Flow { get; private set; }

    /// <inheritdoc/>
    public Flow CalcFlow { get; set => field = value.Copy(); }

    /// <summary>Меняет заданную граничную величину между расчётами, не меняя тип границы и <see cref="CalcFlow"/>.</summary>
    /// <param name="value">
    /// Для <see cref="NodeBorderType.Pressure"/> — положительное абсолютное давление, Па.
    /// Для <see cref="NodeBorderType.MassFlowRate"/> — неотрицательная величина отбора, кг/с (хранится как отрицательный расход).
    /// </param>
    public void SetBoundary(double value)
    {
        if (BorderType == NodeBorderType.Pressure)
        {
            Guard.IsTrue(double.IsFinite(value) && value > 0, nameof(value));
            Flow = Flow with { Pressure = value };
        }
        else
        {
            Guard.IsTrue(double.IsFinite(value) && value >= 0, nameof(value));
            Flow = Flow with { MassFlowRate = -value };
        }
    }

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
