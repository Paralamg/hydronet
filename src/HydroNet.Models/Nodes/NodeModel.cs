using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Nodes;

/// <summary>Общая основа расчётных моделей узлов: идентификатор, граничные условия и расчётное состояние.</summary>
public abstract class NodeModel : INodeModel
{
    /// <summary>Создаёт узел с заданным типом границы и исходными условиями.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="borderType">Величина, заданная в <paramref name="flow"/>.</param>
    /// <param name="flow">Исходные условия узла; они же начальное <see cref="CalcFlow"/>.</param>
    protected NodeModel(long id, NodeBorderType borderType, Flow flow)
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
    public abstract bool IsProducer { get; }

    /// <inheritdoc/>
    public NodeBorderType BorderType { get; }

    /// <inheritdoc/>
    public Flow Flow { get; protected set; }

    /// <inheritdoc/>
    public Flow CalcFlow { get; set; }

    /// <summary>Меняет заданную граничную величину, не меняя тип границы и <see cref="CalcFlow"/>.</summary>
    /// <param name="value">Положительное абсолютное давление, Па, или неотрицательная величина расхода, кг/с.</param>
    /// <param name="massFlowSign">Знак, с которым величина расхода хранится в <see cref="Flow"/>.</param>
    protected void ChangeBoundary(double value, double massFlowSign)
    {
        if (BorderType == NodeBorderType.Pressure)
        {
            GuardPressure(value, nameof(value));
            Flow = Flow with { Pressure = value };
        }
        else
        {
            GuardMassFlowRate(value, nameof(value));
            Flow = Flow with { MassFlowRate = massFlowSign * value };
        }
    }

    /// <summary>Меняет заданную граничную величину указанного типа и возвращает прежнюю.</summary>
    /// <param name="type">Ожидаемый тип границы.</param>
    /// <param name="value">Абсолютное давление, Па, или неотрицательная величина расхода, кг/с.</param>
    /// <returns>Прежнее значение в тех же единицах и с тем же смыслом знака.</returns>
    /// <exception cref="ArgumentException">У узла нет управляемой границы, её тип другой или значение недопустимо.</exception>
    internal virtual double ExchangeBoundary(NodeBorderType type, double value) =>
        throw new ArgumentException($"У узла {Id} ({GetType().Name}) нет управляемой границы.");

    /// <summary>Проверяет тип границы и возвращает заданную величину: давление, Па, или модуль расхода, кг/с.</summary>
    private protected double BoundaryValue(NodeBorderType type)
    {
        if (BorderType != type)
            throw new ArgumentException($"У узла {Id} задана граница {BorderType}, а действие меняет {type}.");
        return type == NodeBorderType.Pressure ? Flow.Pressure : Math.Abs(Flow.MassFlowRate);
    }

    /// <summary>Проверяет, что абсолютное давление конечно и положительно.</summary>
    protected static void GuardPressure(double pressure, string name) =>
        Guard.IsTrue(double.IsFinite(pressure) && pressure > 0, name);

    /// <summary>Проверяет, что начальное абсолютное давление конечно и неотрицательно.</summary>
    protected static void GuardInitialPressure(double pressure, string name) =>
        Guard.IsTrue(double.IsFinite(pressure) && pressure >= 0, name);

    /// <summary>Проверяет, что величина массового расхода конечна и неотрицательна.</summary>
    protected static void GuardMassFlowRate(double massFlowRate, string name) =>
        Guard.IsTrue(double.IsFinite(massFlowRate) && massFlowRate >= 0, name);
}
