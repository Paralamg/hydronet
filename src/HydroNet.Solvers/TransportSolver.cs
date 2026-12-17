using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Transport;

namespace HydroNet.Solvers;

/// <summary>Результат стационарного переноса.</summary>
/// <param name="UnfedNodes">Идентификаторы узлов циркуляции без внешнего питания.</param>
public sealed record TransportResult(IReadOnlyList<long> UnfedNodes);

/// <summary>Переносит массовый состав и удельную энтальпию по заданным расходам.</summary>
public sealed class TransportSolver
{
    private readonly IFluidPropertiesModel _model;

    /// <summary>Задаёт единую модель свойств и общий уровень отсчёта энтальпии.</summary>
    /// <param name="model">Модель среды сети.</param>
    public TransportSolver(IFluidPropertiesModel model)
    {
        Guard.IsNotNull(model);
        _model = model;
    }

    /// <summary>Обновляет состав и температуру узлов и концов активных дуг после проверки балансов.</summary>
    /// <param name="graph">
    /// Сеть с абсолютными давлениями в Па и массовыми расходами в кг/с.
    /// Положительный расход означает подачу в сеть или движение от начала дуги к концу.
    /// </param>
    /// <param name="fill">Состав и температура в К при обратной подаче потребителя.</param>
    /// <param name="options">Пороги активности и баланса в кг/с.</param>
    /// <param name="token">Отмена до публикации результатов.</param>
    /// <returns>Сведения об узлах без питания. Неподвижная среда сохраняет прежнее состояние.</returns>
    /// <remarks>
    /// При линейном расчёте свойств время и память ациклического обхода пропорциональны
    /// числу узлов, дуг и суммарному числу долей в переносимых смесях.
    /// </remarks>
    public TransportResult Solve(Graph graph, InitialFill fill, TransportOptions? options = null,
        CancellationToken token = default)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(fill);
        token.ThrowIfCancellationRequested();
        options ??= new TransportOptions();
        var orientation = FlowOrientation.Build(graph, options);
        var mixing = new NodeMixing(_model);
        Guard.IsTrue(double.IsFinite(fill.Temperature) && fill.Temperature > 0, nameof(fill));
        fill = fill with { Mixture = NodeMixing.Normalize(_model, fill.Mixture) };
        var supplies = PrepareSupplies(orientation, fill, token);
        var nodes = new Flow?[graph.Nodes.Count];
        var entries = new Flow[graph.Arcs.Count];
        var exits = new Flow[graph.Arcs.Count];

        foreach (var component in orientation.Components)
        {
            token.ThrowIfCancellationRequested();
            int i = component[0];
            if (component.Length > 1 || orientation.Incoming[i].Any(a => graph.Arcs[a].Start == graph.Arcs[a].End))
                throw new NotSupportedException("Перенос в циклических компонентах пока не поддерживается.");

            if (supplies[i] is null && orientation.Incoming[i].Count == 0)
                continue;

            var blend = mixing.Combine(Inputs(i));
            Propagate(i, blend);
            CheckBalance(i);
        }

        token.ThrowIfCancellationRequested();
        for (int i = 0; i < nodes.Length; i++)
            if (nodes[i] is { } flow)
                graph.Nodes[i].Model!.CalcFlow = flow;
        for (int a = 0; a < entries.Length; a++)
        {
            int sign = orientation.Signs[a];
            if (sign == 0)
                continue;
            var arc = graph.Arcs[a].Model!;
            arc.InletFlow = sign > 0 ? entries[a] : exits[a];
            arc.OutletFlow = sign > 0 ? exits[a] : entries[a];
        }

        return new TransportResult([]);

        void Propagate(int index, InitialFill blend)
        {
            nodes[index] = WithState(graph.Nodes[index].Model!.CalcFlow, blend);
            foreach (int a in orientation.Outgoing[index])
            {
                token.ThrowIfCancellationRequested();
                var arc = graph.Arcs[a].Model!;
                var (entry, exit) = orientation.Signs[a] > 0
                    ? (arc.InletFlow, arc.OutletFlow) : (arc.OutletFlow, arc.InletFlow);
                if (!double.IsFinite(entry.Pressure) || entry.Pressure <= 0 ||
                    !double.IsFinite(exit.Pressure) || exit.Pressure <= 0)
                    throw new InvalidOperationException(
                        $"На обоих концах активной дуги {arc.Id} требуется конечное положительное абсолютное давление.");

                entries[a] = WithState(entry, blend);
                var temperature = arc.GetOutletTemperature(blend.Temperature);
                var mixture = arc.GetOutletMixture(blend.Mixture);
                Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
                if (!ReferenceEquals(mixture, blend.Mixture))
                    mixture = NodeMixing.Normalize(_model, mixture);
                exits[a] = new Flow(exit.Pressure, exit.MassFlowRate, temperature, mixture).Bind(_model);
            }
        }

        void CheckBalance(int index)
        {
            var outflow = new CompensatedSum();
            outflow.Add(Math.Max(0, -orientation.ExternalFlows[index]));
            foreach (int a in orientation.Outgoing[index])
                outflow.Add(Math.Abs(entries[a].MassFlowRate));

            NodeMixing.CheckBalance(graph.Nodes[index].Id, Inputs(index), nodes[index]!.Value,
                outflow.Value, options.BalanceTolerance);
        }

        IEnumerable<(double Mass, IFluidState State, IFluidMixture Mixture)> Inputs(int index)
        {
            if (supplies[index] is { } supply)
                yield return (supply.MassFlowRate, supply.State, supply.Mixture!);
            foreach (int a in orientation.Incoming[index])
            {
                token.ThrowIfCancellationRequested();
                var exit = exits[a];
                yield return (Math.Abs(exit.MassFlowRate), exit.State, exit.Mixture!);
            }
        }
    }

    private Flow?[] PrepareSupplies(FlowOrientation orientation, InitialFill fill, CancellationToken token)
    {
        var supplies = new Flow?[orientation.Graph.Nodes.Count];
        for (int i = 0; i < supplies.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var node = orientation.Graph.Nodes[i].Model!;
            var source = fill;
            if (node.IsProducer)
            {
                var conditions = node.Flow;
                if (conditions.Mixture is null || !double.IsFinite(conditions.Temperature) || conditions.Temperature <= 0)
                    throw new ArgumentException($"У поставщика {node.Id} требуется состав и положительная конечная температура.");
                source = new InitialFill(NodeMixing.Normalize(_model, conditions.Mixture), conditions.Temperature);
            }

            if (orientation.ExternalFlows[i] > 0)
                supplies[i] = WithState(node.CalcFlow, source);
        }

        return supplies;
    }

    private Flow WithState(Flow flow, InitialFill state) =>
        new Flow(flow.Pressure, flow.MassFlowRate, state.Temperature, state.Mixture).Bind(_model);
}
