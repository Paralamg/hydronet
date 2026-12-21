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
    public Flow CalcFlow { get; set => field = value.Copy(); }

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
