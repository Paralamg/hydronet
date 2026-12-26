using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Numerics;
using HydroNet.Solvers.Transport;

namespace HydroNet.Solvers.Transport;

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
    /// <param name="fill">Состав и температура в К при обратной подаче потребителя и в циклах без питания.</param>
    /// <param name="options">Пороги активности и баланса в кг/с.</param>
    /// <param name="token">Отмена до публикации результатов.</param>
    /// <returns>Сведения об узлах без питания. Неподвижная среда сохраняет прежнее состояние.</returns>
    /// <remarks>
    /// При линейном расчёте свойств время и память ациклического обхода пропорциональны
    /// числу узлов, дуг и суммарному числу долей в переносимых смесях.
    /// Для циклического блока из s узлов с k партиями на входах дополнительно требуется
    /// O(s³ + s²(k + 1)) операций и O(s²) памяти для LU-факторов.
    /// Доли партий в цикле восстанавливаются с абсолютным допуском для каждой доли и их суммы.
    /// Обусловленность системы цикла растёт примерно как кратность рециркуляции, то есть отношение
    /// суммарного прохода через узлы цикла к внешней подаче, поэтому допуск равен 64·ε·s·кратность
    /// в пределах от 10⁻¹² до 10⁻⁹. Начиная с кратности порядка 10⁶ ошибка округления может превысить
    /// предельный допуск, и расчёт откажет из-за потери точности, а не из-за ошибки входных данных.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Недопустимые параметры, отсутствующая модель узла или дуги, несовместимый с моделью среды состав.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Неравные или неконечные расходы на концах дуги, нарушен узловой баланс или превышен исключённый
    /// проходящий расход узла, массовый отток без притока, доли в цикле вне допуска.
    /// </exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён через <paramref name="token"/>.</exception>
    public TransportResult Solve(Graph graph, InitialFill fill, TransportOptions? options = null,
        CancellationToken token = default)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(fill);
        token.ThrowIfCancellationRequested();
        options ??= new TransportOptions();
        var orientation = FlowOrientation.Build(graph, options);
        Guard.IsTrue(double.IsFinite(fill.Temperature) && fill.Temperature > 0, nameof(fill));
        fill = fill with { Mixture = NodeMixing.Normalize(_model, fill.Mixture) };
        var supplies = PrepareSupplies(orientation, fill, token);
        return SolveOriented(orientation, supplies, fill, options.BalanceTolerance, false, token);
    }

    internal TransportResult SolveOriented(FlowOrientation orientation, Flow?[] supplies, InitialFill fill,
        double tolerance, bool dynamicMode, CancellationToken token, TransportBuffers? buffers = null)
    {
        var graph = orientation.Graph;
        // The public solver keeps no state between calls, so a steady call takes buffers of its own.
        buffers ??= new TransportBuffers(graph);
        var mixing = new NodeMixing(_model);
        var nodes = buffers.Nodes;
        var entries = buffers.Entries;
        var exits = buffers.Exits;
        var unfed = new List<long>();

        foreach (var component in orientation.Components)
        {
            token.ThrowIfCancellationRequested();
            int i = component[0];
            if (component.Length > 1 || HasLoop(i))
            {
                var cycle = new ComponentBalance(_model, supplies, exits, dynamicMode);
                var blends = cycle.Solve(component, orientation, fill, token);
                if (cycle.IsUnfed)
                    unfed.AddRange(component.Select(index => graph.Nodes[index].Id));

                for (int j = 0; j < component.Length; j++)
                    Propagate(component[j], blends[j], cycle);
                if (dynamicMode && cycle.IsUnfed)
                    continue;
                foreach (int index in component)
                    CheckBalance(index);
                continue;
            }

            if (supplies[i] is null && orientation.Incoming[i].Count == 0)
            {
                // У принятого слоя возможен отток в пределах невязки без численного притока.
                // Для него используем прежний состав узла, не создавая фиктивную подачу.
                if (dynamicMode && orientation.Outgoing[i].Count != 0)
                {
                    var previous = graph.Nodes[i].Model!.CalcFlow;
                    Propagate(i, previous.Mixture is null ? fill : buffers.Fill(previous.Mixture, previous.Temperature));
                }
                continue;
            }

            var blend = dynamicMode ? DynamicMixing.Combine(_model, CollectInflows(i), buffers) : mixing.Combine(Inputs(i));
            Propagate(i, blend);
            CheckBalance(i);
        }

        token.ThrowIfCancellationRequested();
        for (int i = 0; i < nodes.Length; i++)
            if (nodes[i] is { } flow)
            {
                var node = graph.Nodes[i].Model!;
                node.CalcFlow = Publish(node.CalcFlow, flow);
            }
        for (int a = 0; a < entries.Length; a++)
        {
            int sign = orientation.Signs[a];
            if (sign == 0)
                continue;
            var arc = graph.Arcs[a].Model!;
            arc.InletFlow = Publish(arc.InletFlow, sign > 0 ? entries[a] : exits[a]);
            arc.OutletFlow = Publish(arc.OutletFlow, sign > 0 ? exits[a] : entries[a]);
        }

        return new TransportResult(unfed);

        Flow Publish(Flow current, Flow transported) => dynamicMode
            ? PublishDynamic(current, transported, _model)
            : transported;

        bool IsLoop(int a) => orientation.Starts[a] == orientation.Ends[a];

        bool HasLoop(int index)
        {
            var incoming = orientation.Incoming[index];
            for (int k = 0; k < incoming.Count; k++)
                if (IsLoop(incoming[k]))
                    return true;
            return false;
        }

        void Propagate(int index, InitialFill blend, ComponentBalance? cycle = null)
        {
            nodes[index] = WithState(graph.Nodes[index].Model!.CalcFlow, blend);
            var outgoing = orientation.Outgoing[index];
            for (int k = 0; k < outgoing.Count; k++)
            {
                int a = outgoing[k];
                token.ThrowIfCancellationRequested();
                var arc = graph.Arcs[a].Model!;
                var (entry, exit) = orientation.Signs[a] > 0
                    ? (arc.InletFlow, arc.OutletFlow) : (arc.OutletFlow, arc.InletFlow);
                if (!double.IsFinite(entry.Pressure) || entry.Pressure <= 0 ||
                    !double.IsFinite(exit.Pressure) || exit.Pressure <= 0)
                    throw new InvalidOperationException(
                        $"На обоих концах активной дуги {arc.Id} требуется конечное положительное абсолютное давление.");

                if (dynamicMode)
                {
                    entry = entry with { MassFlowRate = orientation.ArcRates[a] };
                    exit = exit with { MassFlowRate = orientation.ArcRates[a] };
                }
                entries[a] = WithState(entry, blend);
                var temperature = arc.GetOutletTemperature(blend.Temperature);
                var mixture = arc.GetOutletMixture(blend.Mixture);
                Guard.IsNotNull(mixture);
                var destination = orientation.Signs[a] > 0 ? graph.Arcs[a].End : graph.Arcs[a].Start;
                if (cycle?.Contains(destination) == true &&
                    (temperature != blend.Temperature || !SameComposition(blend.Mixture, mixture)))
                    throw new InvalidOperationException($"Дуга {arc.Id} в цикле меняет температуру или состав.");

                Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
                if (!ReferenceEquals(mixture, blend.Mixture))
                    mixture = buffers.Normalize(_model, mixture);
                exits[a] = new Flow(exit.Pressure, exit.MassFlowRate, temperature, mixture).Bind(_model);
            }
        }

        void CheckBalance(int index)
        {
            var outflow = new CompensatedSum();
            outflow.Add(orientation.WithdrawalRates[index]);
            var outgoing = orientation.Outgoing[index];
            for (int k = 0; k < outgoing.Count; k++)
                if (!IsLoop(outgoing[k]))
                    outflow.Add(Math.Abs(orientation.ArcRates[outgoing[k]]));

            var node = nodes[index]!.Value;
            double allowed = dynamicMode ? orientation.BalanceTolerances[index] : tolerance;
            if (dynamicMode)
            {
                var inflow = new CompensatedSum();
                foreach (var flow in CollectInflows(index))
                    inflow.Add(Math.Abs(flow.MassFlowRate));
                if (buffers.IsBalanced(_model, node, inflow.Value, outflow.Value, allowed))
                    return;
            }
            NodeMixing.CheckBalance(graph.Nodes[index].Id, Inputs(index), node, outflow.Value, allowed);
        }

        List<Flow> CollectInflows(int index)
        {
            var inflows = buffers.Inflows;
            inflows.Clear();
            if (supplies[index] is { } supply)
                inflows.Add(supply);
            var incoming = orientation.Incoming[index];
            for (int k = 0; k < incoming.Count; k++)
            {
                token.ThrowIfCancellationRequested();
                if (!IsLoop(incoming[k]))
                    inflows.Add(exits[incoming[k]]);
            }
            return inflows;
        }

        IEnumerable<(double Mass, IFluidState State, IFluidMixture Mixture)> Inputs(int index) =>
            Inflows(index).Select(flow => (Math.Abs(flow.MassFlowRate), flow.State, flow.Mixture!));

        IEnumerable<Flow> Inflows(int index)
        {
            if (supplies[index] is { } supply)
                yield return supply;
            foreach (int a in orientation.Incoming[index])
            {
                token.ThrowIfCancellationRequested();
                // Вклад проверенной консервативной петли одинаков на входе и выходе.
                if (IsLoop(a))
                    continue;
                yield return exits[a];
            }
        }
    }

    internal static Flow PublishDynamic(Flow current, Flow transported, IFluidPropertiesModel networkModel)
    {
        var destination = current.PropertiesModel ?? networkModel;
        destination.Validate(transported.Mixture!);
        return new Flow(current.Pressure, current.MassFlowRate, transported.Temperature, transported.Mixture)
            .Bind(destination);
    }

    internal static bool SameComposition(IFluidMixture entry, IFluidMixture exit)
    {
        if (ReferenceEquals(entry, exit))
            return true;
        if (entry.Fractions.Count != exit.Fractions.Count)
            return false;
        foreach (var (id, fraction) in entry.Fractions)
            if (!exit.Fractions.TryGetValue(id, out double value) || value != fraction)
                return false;
        return true;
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
