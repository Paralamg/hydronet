using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Nodes;

/// <summary>Внутренний узел сети с нулевым внешним массовым расходом.</summary>
/// <remarks>Для внутреннего узла задан внешний расход, равный нулю.</remarks>
public sealed class JunctionModel : NodeModel
{
    /// <summary>Создаёт узел, давление в котором определяется стационарным расчётом.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public JunctionModel(long id, double initialPressure = 0)
        : base(id, NodeBorderType.MassFlowRate, new Flow(ValidInitialPressure(initialPressure), 0))
    {
    }

    /// <inheritdoc/>
    public override bool IsProducer => false;

    private static double ValidInitialPressure(double initialPressure)
    {
        GuardInitialPressure(initialPressure, nameof(initialPressure));
        return initialPressure;
    }
}
