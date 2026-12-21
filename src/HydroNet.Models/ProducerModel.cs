using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models;

/// <summary>Поставщик с заданным давлением или массовым расходом подачи.</summary>
public sealed class ProducerModel : INodeModel
{
    private ProducerModel(long id, NodeBorderType borderType, Flow flow)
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
    public bool IsProducer => true;

    /// <inheritdoc/>
    public NodeBorderType BorderType { get; }

    /// <inheritdoc/>
    public Flow Flow { get; private set; }

    /// <inheritdoc/>
    public Flow CalcFlow { get; set => field = value.Copy(); }

    /// <summary>Меняет заданную граничную величину между расчётами, не меняя тип границы, состав, температуру и <see cref="CalcFlow"/>.</summary>
    /// <param name="value">
    /// Для <see cref="NodeBorderType.Pressure"/> — положительное абсолютное давление, Па.
    /// Для <see cref="NodeBorderType.MassFlowRate"/> — неотрицательный массовый расход подачи в сеть, кг/с.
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
            Flow = Flow with { MassFlowRate = value };
        }
    }

    /// <summary>Задаёт состав и температуру подачи для следующего расчёта или шага.</summary>
    /// <param name="mixture">Массовый состав подачи.</param>
    /// <param name="temperature">Положительная конечная абсолютная температура, К.</param>
    /// <remarks>Сохраняет заданные давление и расход, а также принятое состояние <see cref="CalcFlow"/>.</remarks>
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
        Guard.IsTrue(double.IsFinite(pressure) && pressure > 0, nameof(pressure));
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
        Guard.IsTrue(double.IsFinite(massFlowRate) && massFlowRate >= 0, nameof(massFlowRate));
        Guard.IsTrue(double.IsFinite(initialPressure) && initialPressure >= 0, nameof(initialPressure));
        Guard.IsNotNull(mixture);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        return new ProducerModel(id, NodeBorderType.MassFlowRate,
            new Flow(initialPressure, massFlowRate, temperature, mixture));
    }
}
