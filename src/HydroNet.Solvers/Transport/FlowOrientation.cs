using CommunityToolkit.Diagnostics;
using HydroNet.Network;

namespace HydroNet.Solvers.Transport;

/// <summary>Ориентация переноса для текущих массовых расходов графа.</summary>
internal sealed class FlowOrientation
{
    private FlowOrientation(Graph graph, int[] signs, List<int>[] incoming, List<int>[] outgoing, double[] externalFlows)
    {
        Graph = graph;
        Signs = signs;
        Incoming = incoming;
        Outgoing = outgoing;
        ExternalFlows = externalFlows;
        Components = FlowComponents.Order(graph, signs);
    }

    /// <summary>Исходный граф с геометрическими концами дуг.</summary>
    public Graph Graph { get; }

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
        for (int i = 0; i < signs.Length; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model ?? throw new ArgumentException($"Дуга {arc.Id} не имеет модели.", nameof(graph));
            double rate = model.InletFlow.MassFlowRate;
            if (!double.IsFinite(rate) || rate != model.OutletFlow.MassFlowRate)
                throw new InvalidOperationException($"Для дуги {arc.Id} требуются равные конечные массовые расходы на обоих концах.");

            int from = indices[arc.Start];
            int to = indices[arc.End];
            double mass = Math.Abs(rate);
            if (rate < 0)
                (from, to) = (to, from);

            bool active = mass > options.ZeroFlow;
            bool isLoop = from == to;
            balances[from].Add(-mass, active, isLoop);
            balances[to].Add(mass, active, isLoop);
            if (!active)
                continue;

            signs[i] = Math.Sign(rate);
            outgoing[from].Add(i);
            incoming[to].Add(i);
        }

        var externalFlows = new double[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            var node = graph.Nodes[i];
            var model = node.Model ?? throw new ArgumentException($"Узел {node.Id} не имеет модели.", nameof(graph));
            double external = model.CalcFlow.MassFlowRate;
            if (!double.IsFinite(external))
                throw new InvalidOperationException($"Узел {node.Id} имеет неконечный внешний массовый расход.");

            bool active = Math.Abs(external) > options.ZeroFlow;
            externalFlows[i] = active ? external : 0;
            balances[i].Add(external, active);
            balances[i].Check(node.Id, options.BalanceTolerance);
            if (incoming[i].Count == 0 && externalFlows[i] <= 0 && (outgoing[i].Count != 0 || externalFlows[i] < 0))
                throw new InvalidOperationException($"Узел {node.Id} имеет массовый отток без притока.");
        }

        return new FlowOrientation(graph, signs, incoming, outgoing, externalFlows);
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
            if (!(Math.Abs(fullBalance) <= tolerance && Math.Abs(activeBalance) <= tolerance))
                throw new InvalidOperationException(
                    $"Невязка массового баланса узла {nodeId} до отсечения {fullBalance:G17} кг/с, " +
                    $"после отсечения {activeBalance:G17} кг/с при допуске {tolerance:G17} кг/с.");
        }
    }
}
