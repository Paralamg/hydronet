using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;

namespace HydroNet.Solvers.Transport;

/// <summary>Рабочие буферы нестационарного переноса, переиспользуемые между внутренними шагами.</summary>
/// <remarks>Занимает O(N + M) памяти для N узлов и M дуг. Один экземпляр обслуживает один расчёт одновременно.</remarks>
internal sealed class TransportBuffers(Graph graph)
{
    // Mixtures are immutable, so within one step it is enough to check every instance once.
    private readonly HashSet<IFluidMixture> _normalized = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(IFluidMixture Mixture, double Temperature)> _balanced = [];
    private InitialFill? _fill;

    /// <summary>Граф, под размеры которого выделены буферы.</summary>
    public Graph Graph { get; } = graph;

    /// <summary>Рассчитанные состояния узлов.</summary>
    public Flow?[] Nodes { get; } = new Flow?[graph.Nodes.Count];

    /// <summary>Состояния на входе активных дуг по направлению потока.</summary>
    public Flow[] Entries { get; } = new Flow[graph.Arcs.Count];

    /// <summary>Состояния на выходе активных дуг по направлению потока.</summary>
    public Flow[] Exits { get; } = new Flow[graph.Arcs.Count];

    /// <summary>Притоки одного узла.</summary>
    public List<Flow> Inflows { get; } = [];

    /// <summary>Сбрасывает данные предыдущего шага, сохраняя выделенную память.</summary>
    public void Clear()
    {
        Array.Clear(Nodes);
        Array.Clear(Entries);
        Array.Clear(Exits);
        Inflows.Clear();
        _normalized.Clear();
        _balanced.Clear();
        _fill = null;
    }

    /// <summary>То же, что <see cref="NodeMixing.Normalize"/>, с одной проверкой каждой смеси за шаг.</summary>
    public IFluidMixture Normalize(IFluidPropertiesModel model, IFluidMixture mixture)
    {
        if (_normalized.Contains(mixture))
            return mixture;
        var result = NodeMixing.Normalize(model, mixture);
        if (ReferenceEquals(result, mixture))
            _normalized.Add(mixture);
        return result;
    }

    /// <summary>Возвращает заполнение, не создавая новое, если состав и температура совпали с предыдущим вызовом.</summary>
    public InitialFill Fill(IFluidMixture mixture, double temperature)
    {
        if (_fill is null || !ReferenceEquals(_fill.Mixture, mixture) || _fill.Temperature != temperature)
            _fill = new InitialFill(mixture, temperature);
        return _fill;
    }

    /// <summary>
    /// Подтверждает без вычисления свойств балансы, которые заведомо пройдут <see cref="NodeMixing.CheckBalance"/>.
    /// </summary>
    /// <param name="model">Модель среды.</param>
    /// <param name="node">Состояние узла после смешения.</param>
    /// <param name="inflow">Сумма притоков из <see cref="Inflows"/>, кг/с.</param>
    /// <param name="outflow">Сумма оттоков, кг/с.</param>
    /// <param name="tolerance">Допуск баланса, кг/с.</param>
    /// <returns><see langword="false"/>, если требуется полная проверка.</returns>
    public bool IsBalanced(IFluidPropertiesModel model, Flow node, double inflow, double outflow, double tolerance)
    {
        // With one fluid at one pressure every component residual is w * (in - out) with w <= 1 and the energy residual
        // is h * (in - out), so the mass residual bounds both; the full check allows for rounding on top of that.
        if (!model.CanCacheSpecificEnthalpy || !(Math.Abs(inflow - outflow) <= tolerance))
            return false;
        foreach (var flow in Inflows)
            if (!ReferenceEquals(flow.Mixture, node.Mixture) || flow.Temperature != node.Temperature ||
                flow.Pressure != node.Pressure)
                return false;

        // The first node with a fluid takes the full check, which also rejects a fluid with invalid properties.
        return !_balanced.Add((node.Mixture!, node.Temperature));
    }
}
