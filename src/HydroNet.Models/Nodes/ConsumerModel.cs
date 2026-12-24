using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Nodes;

/// <summary>Потребитель с заданным давлением или массовым расходом отбора.</summary>
public sealed class ConsumerModel : NodeModel
{
    private ConsumerModel(long id, NodeBorderType borderType, Flow flow)
        : base(id, borderType, flow)
    {
    }

    /// <inheritdoc/>
    public override bool IsProducer => false;

    /// <summary>Меняет заданную граничную величину между расчётами, не меняя тип границы и <see cref="NodeModel.CalcFlow"/>.</summary>
    /// <param name="value">
    /// Для <see cref="NodeBorderType.Pressure"/> — положительное абсолютное давление, Па.
    /// Для <see cref="NodeBorderType.MassFlowRate"/> — неотрицательная величина отбора, кг/с (хранится как отрицательный расход).
    /// </param>
    public void SetBoundary(double value) => ChangeBoundary(value, -1);

    /// <inheritdoc/>
    internal override double ExchangeBoundary(NodeBorderType type, double value)
    {
        var previous = BoundaryValue(type);
        SetBoundary(value);
        return previous;
    }

    /// <summary>Создаёт потребителя с заданным давлением. Внешний расход определяется балансом сети.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="pressure">Положительное абсолютное давление, Па.</param>
    public static ConsumerModel FromPressure(long id, double pressure)
    {
        GuardPressure(pressure, nameof(pressure));
        return new ConsumerModel(id, NodeBorderType.Pressure, new Flow(pressure, 0));
    }

    /// <summary>Создаёт потребителя с заданным отбором.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="massFlowRate">Неотрицательная величина массового отбора, кг/с. В балансе ей соответствует отрицательный расход.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public static ConsumerModel FromMassFlowRate(long id, double massFlowRate, double initialPressure = 0)
    {
        GuardMassFlowRate(massFlowRate, nameof(massFlowRate));
        GuardInitialPressure(initialPressure, nameof(initialPressure));
        return new ConsumerModel(id, NodeBorderType.MassFlowRate,
            new Flow(initialPressure, -massFlowRate));
    }
}
