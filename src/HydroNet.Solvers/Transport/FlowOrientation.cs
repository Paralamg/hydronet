using CommunityToolkit.Diagnostics;
using HydroNet.Network;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Transport;

/// <summary>Ориентация переноса для текущих массовых расходов графа.</summary>
internal sealed class FlowOrientation
{
    private FlowOrientation(Graph graph, int[] signs, List<int>[] incoming, List<int>[] outgoing,
        double[] externalFlows, double[] arcRates, double[] supplyRates, double[] withdrawalRates, double[] tolerances)
    {
        BalanceTolerances = tolerances;
        Graph = graph;
        Signs = signs;
        Incoming = incoming;
        Outgoing = outgoing;
        ExternalFlows = externalFlows;
        ArcRates = arcRates;
        SupplyRates = supplyRates;
        WithdrawalRates = withdrawalRates;
        Components = FlowComponents.Order(graph, signs);
    }

    /// <summary>Исходный граф с геометрическими концами дуг.</summary>
    public Graph Graph { get; }

    internal IReadOnlyList<double> BalanceTolerances { get; }

    /// <summary>Знаки расходов в порядке <see cref="Network.Graph.Arcs"/> с нулём для исключённых дуг.</summary>
    public IReadOnlyList<int> Signs { get; }

    /// <summary>Индексы узлов по сильно связанным компонентам в топологическом порядке.</summary>
    public IReadOnlyList<int[]> Components { get; }

    /// <summary>Индексы активных входящих дуг для каждого узла из <see cref="Network.Graph.Nodes"/>.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Incoming { get; }

    /// <summary>Индексы активных исходящих дуг для каждого узла из <see cref="Network.Graph.Nodes"/>.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Outgoing { get; }

    /// <summary>Внешние расходы после отсечения по индексам узлов, кг/с. Подача положительна.</summary>
    public IReadOnlyList<double> ExternalFlows { get; }

    /// <summary>Расходы активных дуг в порядке графа, кг/с, знак положителен от начала к концу.</summary>
    public IReadOnlyList<double> ArcRates { get; }

    /// <summary>Суммарные внешние и волновые притоки в узлы, кг/с.</summary>
    public IReadOnlyList<double> SupplyRates { get; }

    /// <summary>Суммарные внешние и волновые отборы из узлов, кг/с.</summary>
    public IReadOnlyList<double> WithdrawalRates { get; }

    /// <summary>
    /// Проверяет массовые расходы на концах дуг и узловые балансы и строит порядок переноса
    /// за O(N + M) времени и памяти для N узлов и M дуг.
    /// </summary>
    public static FlowOrientation Build(Graph graph, TransportOptions options)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(options);
        Guard.IsTrue(double.IsFinite(options.ZeroFlow) && options.ZeroFlow >= 0, nameof(options.ZeroFlow));
        Guard.IsTrue(double.IsFinite(options.BalanceTolerance) && options.BalanceTolerance > 0,
            nameof(options.BalanceTolerance));

        return BuildCore(graph, options.ZeroFlow, options.BalanceTolerance, null, 0);
    }

    /// <summary>Строит ориентацию переноса по интегралам <see cref="StepFlows"/> за O(N + M) времени и памяти.</summary>
    /// <param name="graph">Граф переноса.</param>
    /// <param name="flows">Интегралы концевых и внешних расходов, кг.</param>
    /// <param name="dt">Продолжительность интегрирования, с.</param>
    /// <param name="tolerance">Допустимая невязка текущего гидравлического слоя, кг/с.</param>
    public static FlowOrientation BuildDynamic(Graph graph, StepFlows flows, double dt, double tolerance)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(flows);
        Guard.IsTrue(ReferenceEquals(graph, flows.Graph), nameof(flows));
        Guard.IsTrue(double.IsFinite(dt) && dt > 0, nameof(dt));
        Guard.IsTrue(double.IsFinite(tolerance) && tolerance > 0, nameof(tolerance));
        flows.PrepareBalance(dt);
        return BuildCore(graph, 0, tolerance, flows, dt);
    }

    private static FlowOrientation BuildCore(Graph graph, double zeroFlow, double tolerance, StepFlows? flows, double dt)
    {
        int nodeCount = graph.Nodes.Count;
        var indices = new Dictionary<Node, int>(nodeCount);
        var balances = new NodeMass[nodeCount];
        var incoming = new List<int>[nodeCount];
        var outgoing = new List<int>[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            indices.Add(graph.Nodes[i], i);
            incoming[i] = [];
            outgoing[i] = [];
        }

        var signs = new int[graph.Arcs.Count];
        var arcRates = new double[signs.Length];
        var supplies = new CompensatedSum[nodeCount];
        var withdrawals = new CompensatedSum[nodeCount];
        for (int i = 0; i < signs.Length; i++)
        {
            var arc = graph.Arcs[i];
            int from = indices[arc.Start];
            int to = indices[arc.End];
            double rate;
            double endRate;
            if (flows is null)
            {
                var model = arc.Model ?? throw new ArgumentException($"Дуга {arc.Id} не имеет модели.", nameof(graph));
                rate = model.InletFlow.MassFlowRate;
                endRate = model.OutletFlow.MassFlowRate;
            }
            else
            {
                rate = flows.StartMass[i] / dt;
                endRate = flows.EndMass[i] / dt;
                if (flows.IsWave(i))
                {
                    if (!double.IsFinite(rate) || !double.IsFinite(endRate))
                        throw new InvalidOperationException($"Дуга {arc.Id} имеет неконечный средний массовый расход.");

                    bool balancedLoop = from == to && rate == endRate;
                    balances[from].Add(-rate, active: true, isLoop: balancedLoop);
                    balances[to].Add(endRate, active: true, isLoop: balancedLoop);
                    AddSource(from, -rate, supplies, withdrawals);
                    AddSource(to, endRate, supplies, withdrawals);
                    continue;
                }
            }

            if (flows is not null && double.IsFinite(rate) && double.IsFinite(endRate) && rate != endRate)
                throw new InvalidOperationException(
                    $"Для дуги {arc.Id} без модели партий перенос неоднородной среды при изменении запаса " +
                    $"не поддерживается. Средние расходы на концах равны {rate:G17} и {endRate:G17} кг/с.");
            if (!double.IsFinite(rate) || rate != endRate)
                throw new InvalidOperationException($"Для дуги {arc.Id} требуются равные конечные массовые расходы на обоих концах.");

            double mass = Math.Abs(rate);
            if (rate < 0)
                (from, to) = (to, from);

            bool active = mass > zeroFlow;
            bool isLoop = from == to;
            balances[from].Add(-mass, active, isLoop);
            balances[to].Add(mass, active, isLoop);
            if (!active)
                continue;

            arcRates[i] = rate;
            signs[i] = Math.Sign(rate);
            outgoing[from].Add(i);
            incoming[to].Add(i);
        }

        var externalFlows = new double[nodeCount];
        var supplyRates = new double[nodeCount];
        var withdrawalRates = new double[nodeCount];
        var tolerances = new double[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            var node = graph.Nodes[i];
            double external;
            if (flows is null)
            {
                var model = node.Model ?? throw new ArgumentException($"Узел {node.Id} не имеет модели.", nameof(graph));
                external = model.CalcFlow.MassFlowRate;
            }
            else
                external = flows.ExternalMass[i] / dt;

            if (!double.IsFinite(external))
                throw new InvalidOperationException($"Узел {node.Id} имеет неконечный внешний массовый расход.");

            bool active = Math.Abs(external) > zeroFlow;
            externalFlows[i] = active ? external : 0;
            balances[i].Add(external, active);
            AddSource(i, externalFlows[i], supplies, withdrawals);
            supplyRates[i] = supplies[i].Value;
            withdrawalRates[i] = withdrawals[i].Value;
            if (!double.IsFinite(supplyRates[i]) || !double.IsFinite(withdrawalRates[i]))
                throw new InvalidOperationException($"Узел {node.Id} имеет неконечный суммарный приток или отбор.");

            // В невязку трапеции предыдущий принятый слой входит с весом 1/2.
            double integratedTolerance = flows is null
                ? tolerance
                : 0.5 * tolerance + 0.5 * Math.Abs(flows.PreviousBalance(i));
            tolerances[i] = integratedTolerance;
            balances[i].Check(node.Id, integratedTolerance);
            if (flows is null && incoming[i].Count == 0 && supplyRates[i] <= 0 && (outgoing[i].Count != 0 || withdrawalRates[i] > 0))
                throw new InvalidOperationException($"Узел {node.Id} имеет массовый отток без притока.");
        }

        return new FlowOrientation(graph, signs, incoming, outgoing, externalFlows, arcRates, supplyRates, withdrawalRates, tolerances);
    }

    private static void AddSource(int nodeIndex, double rate, CompensatedSum[] supplies, CompensatedSum[] withdrawals)
    {
        if (rate > 0)
            supplies[nodeIndex].Add(rate);
        else if (rate < 0)
            withdrawals[nodeIndex].Add(-rate);
    }

    private struct NodeMass
    {
        private CompensatedSum _full;
        private CompensatedSum _active;
        private CompensatedSum _discardedIn;
        private CompensatedSum _discardedOut;

        /// <summary>Добавляет вклад в узел: приток положителен, отток отрицателен.</summary>
        public void Add(double mass, bool active, bool isLoop = false)
        {
            if (!active)
            {
                if (mass >= 0)
                    _discardedIn.Add(mass);
                else
                    _discardedOut.Add(-mass);
            }

            // Петля участвует в переносе, а оба её вклада в узловой баланс сокращаются.
            if (isLoop)
                return;

            _full.Add(mass);
            if (active)
                _active.Add(mass);
        }

        public readonly void Check(long nodeId, double tolerance)
        {
            // A stream through the node enters and leaves it, so the discarded throughput is the larger side
            // rather than the sum of both: a noise loop below the zero-flow threshold never exceeds it.
            double discarded = Math.Max(_discardedIn.Value, _discardedOut.Value);
            if (!double.IsFinite(discarded) || discarded > tolerance)
                throw new InvalidOperationException(
                    $"Проходящий исключённый расход узла {nodeId} равен {discarded:G17} кг/с при допуске {tolerance:G17} кг/с.");

            double fullBalance = _full.Value;
            double activeBalance = _active.Value;
            if (!double.IsFinite(tolerance) || !(Math.Abs(fullBalance) <= tolerance && Math.Abs(activeBalance) <= tolerance))
                throw new InvalidOperationException(
                    $"Невязка массового баланса узла {nodeId} до отсечения {fullBalance:G17} кг/с, " +
                    $"после отсечения {activeBalance:G17} кг/с при допуске {tolerance:G17} кг/с.");
        }
    }
}
