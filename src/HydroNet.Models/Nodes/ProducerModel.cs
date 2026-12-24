using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Nodes;

/// <summary>Поставщик с заданным давлением или массовым расходом подачи.</summary>
public sealed class ProducerModel : NodeModel
{
    private ProducerModel(long id, NodeBorderType borderType, Flow flow)
        : base(id, borderType, flow)
    {
    }

    /// <inheritdoc/>
    public override bool IsProducer => true;

    /// <summary>Меняет заданную граничную величину между расчётами, не меняя тип границы, состав, температуру и <see cref="NodeModel.CalcFlow"/>.</summary>
    /// <param name="value">
    /// Для <see cref="NodeBorderType.Pressure"/> — положительное абсолютное давление, Па.
    /// Для <see cref="NodeBorderType.MassFlowRate"/> — неотрицательный массовый расход подачи в сеть, кг/с.
    /// </param>
    public void SetBoundary(double value) => ChangeBoundary(value, 1);

    /// <inheritdoc/>
    internal override double ExchangeBoundary(NodeBorderType type, double value)
    {
        var previous = BoundaryValue(type);
        SetBoundary(value);
        return previous;
    }

    /// <summary>Задаёт состав и температуру подачи для следующего расчёта или шага.</summary>
    /// <param name="mixture">Массовый состав подачи.</param>
    /// <param name="temperature">Положительная конечная абсолютная температура, К.</param>
    /// <remarks>Сохраняет заданные давление и расход, а также принятое состояние <see cref="NodeModel.CalcFlow"/>.</remarks>
    public void SetSupply(IFluidMixture mixture, double temperature)
    {
        Guard.IsNotNull(mixture);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        Flow = Flow with { Mixture = mixture, Temperature = temperature };
    }

    /// <summary>Создаёт поставщика с заданным давлением. Внешний расход определяется балансом сети.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="pressure">Положительное абсолютное давление, Па.</param>
    /// <param name="mixture">Массовый состав подачи.</param>
    /// <param name="temperature">Температура подачи, К.</param>
    public static ProducerModel FromPressure(long id, double pressure, IFluidMixture mixture, double temperature)
    {
        GuardPressure(pressure, nameof(pressure));
        Guard.IsNotNull(mixture);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        return new ProducerModel(id, NodeBorderType.Pressure, new Flow(pressure, 0, temperature, mixture));
    }

    /// <summary>Создаёт поставщика с заданным расходом подачи.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="massFlowRate">Неотрицательный массовый расход подачи в сеть, кг/с.</param>
    /// <param name="mixture">Массовый состав подачи.</param>
    /// <param name="temperature">Температура подачи, К.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public static ProducerModel FromMassFlowRate(long id, double massFlowRate, IFluidMixture mixture,
        double temperature, double initialPressure = 0)
    {
        GuardMassFlowRate(massFlowRate, nameof(massFlowRate));
        GuardInitialPressure(initialPressure, nameof(initialPressure));
        Guard.IsNotNull(mixture);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        return new ProducerModel(id, NodeBorderType.MassFlowRate,
            new Flow(initialPressure, massFlowRate, temperature, mixture));
    }
}
