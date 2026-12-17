using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models;

/// <summary>Внутренний узел сети с нулевым внешним приведённым расходом.</summary>
public sealed class NodeModel : INodeModel
{
    /// <summary>Создаёт узел, давление в котором определяется стационарным расчётом.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="initialPressure">Начальное абсолютное давление, Па. Ноль оставляет выбор решателю.</param>
    public NodeModel(long id, double initialPressure = 0)
    {
        Guard.IsTrue(double.IsFinite(initialPressure) && initialPressure >= 0, nameof(initialPressure));

        Id = id;
        Flow = new HydraulicFlow(initialPressure, 0);
        CalcFlow = Flow;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <summary>Для внутреннего узла задан внешний расход, равный нулю.</summary>
    public NodeBorderType BorderType => NodeBorderType.StandardVolumetricFlowRate;

    /// <inheritdoc/>
    public HydraulicFlow Flow { get; }

    /// <inheritdoc/>
    public HydraulicFlow CalcFlow { get; set; }
}
