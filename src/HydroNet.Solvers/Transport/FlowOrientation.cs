using CommunityToolkit.Diagnostics;
using HydroNet.Network;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Transport;

/// <summary>Ориентация переноса для текущих массовых расходов графа.</summary>
internal sealed class FlowOrientation
{
    private readonly FlowComponentOrder _order;
    private readonly int[] _signs;
    private readonly List<int>[] _incoming;
    private readonly List<int>[] _outgoing;
    private readonly NodeMass[] _balances;
    private readonly CompensatedSum[] _supplies;
    private readonly CompensatedSum[] _withdrawals;
    private readonly double[] _externalFlows;
    private readonly double[] _arcRates;
    private readonly double[] _supplyRates;
    private readonly double[] _withdrawalRates;
    private readonly double[] _tolerances;
    private IReadOnlyList<int[]>? _components;

    /// <summary>Выделяет O(N + M) памяти для графа с N узлами и M дугами; данные появляются после <see cref="Update"/>.</summary>
    /// <param name="graph">Граф с неизменным порядком узлов и дуг на время использования буферов.</param>
    internal FlowOrientation(Graph graph)
    {
        Guard.IsNotNull(graph);
        Graph = graph;
        int nodeCount = graph.Nodes.Count;
        int arcCount = graph.Arcs.Count;
        _order = new FlowComponentOrder(graph);
        _incoming = new List<int>[nodeCount];
        _outgoing = new List<int>[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            _incoming[i] = [];
            _outgoing[i] = [];
        }

        _signs = new int[arcCount];
        _arcRates = new double[arcCount];
        _balances = new NodeMass[nodeCount];
        _supplies = new CompensatedSum[nodeCount];
        _withdrawals = new CompensatedSum[nodeCount];
        _externalFlows = new double[nodeCount];
        _supplyRates = new double[nodeCount];
        _withdrawalRates = new double[nodeCount];
        _tolerances = new double[nodeCount];
    }

    /// <summary>Исходный граф с геометрическими концами дуг.</summary>
    public Graph Graph { get; }

    internal IReadOnlyList<double> BalanceTolerances => _tolerances;

    /// <summary>Индексы узлов <see cref="Arc.Start"/> в порядке дуг.</summary>
    internal IReadOnlyList<int> Starts => _order.Starts;

    /// <summary>Индексы узлов <see cref="Arc.End"/> в порядке дуг.</summary>
    internal IReadOnlyList<int> Ends => _order.Ends;

    /// <summary>Знаки расходов в порядке <see cref="Network.Graph.Arcs"/> с нулём для исключённых дуг.</summary>
    public IReadOnlyList<int> Signs => _signs;

    /// <summary>Индексы узлов по сильно связанным компонентам в топологическом порядке.</summary>
    public IReadOnlyList<int[]> Components => _components ??
        throw new InvalidOperationException("Ориентация переноса ещё не построена.");

    /// <summary>Индексы активных входящих дуг для каждого узла из <see cref="Network.Graph.Nodes"/>.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Incoming => _incoming;

    /// <summary>Индексы активных исходящих дуг для каждого узла из <see cref="Network.Graph.Nodes"/>.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Outgoing => _outgoing;

    /// <summary>Внешние расходы после отсечения по индексам узлов, кг/с. Подача положительна.</summary>
    public IReadOnlyList<double> ExternalFlows => _externalFlows;

    /// <summary>Расходы активных дуг в порядке графа, кг/с, знак положителен от начала к концу.</summary>
    public IReadOnlyList<double> ArcRates => _arcRates;

    /// <summary>Суммарные внешние и волновые притоки в узлы, кг/с.</summary>
    public IReadOnlyList<double> SupplyRates => _supplyRates;

    /// <summary>Суммарные внешние и волновые отборы из узлов, кг/с.</summary>
    public IReadOnlyList<double> WithdrawalRates => _withdrawalRates;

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

        var orientation = new FlowOrientation(graph);
        orientation.Fill(options.ZeroFlow, options.BalanceTolerance, null, 0);
        return orientation;
    }

    /// <summary>Строит ориентацию переноса по интегралам <see cref="StepFlows"/> за O(N + M) времени и памяти.</summary>
    /// <param name="graph">Граф переноса.</param>
    /// <param name="flows">Интегралы концевых и внешних расходов, кг.</param>
    /// <param name="dt">Продолжительность интегрирования, с.</param>
    /// <param name="tolerance">Допустимая невязка текущего гидравлического слоя, кг/с.</param>
    public static FlowOrientation BuildDynamic(Graph graph, StepFlows flows, double dt, double tolerance)
    {
        var orientation = new FlowOrientation(graph);
        orientation.Update(flows, dt, tolerance);
        return orientation;
    }

    /// <summary>
    /// Перестраивает ориентацию по новым интегралам, как <see cref="BuildDynamic"/>, в уже выделенных буферах.
    /// </summary>
    /// <param name="flows">Интегралы концевых и внешних расходов того же графа, кг.</param>
    /// <param name="dt">Продолжительность интегрирования, с.</param>
    /// <param name="tolerance">Допустимая невязка текущего гидравлического слоя, кг/с.</param>
    /// <remarks>
    /// O(N + M) времени; новая память нужна только для циклических компонент. Ранее полученные из свойств списки
    /// меняются вместе с ориентацией. После исключения данные недействительны до следующего успешного вызова.
    /// </remarks>
    public void Update(StepFlows flows, double dt, double tolerance)
    {
        Guard.IsNotNull(flows);
        Guard.IsTrue(ReferenceEquals(Graph, flows.Graph), nameof(flows));
        Guard.IsTrue(double.IsFinite(dt) && dt > 0, nameof(dt));
        Guard.IsTrue(double.IsFinite(tolerance) && tolerance > 0, nameof(tolerance));
        flows.PrepareBalance(dt);
        Fill(0, tolerance, flows, dt);
    }

    private void Fill(double zeroFlow, double tolerance, StepFlows? flows, double dt)
    {
        var graph = Graph;
        int nodeCount = _incoming.Length;
        for (int i = 0; i < nodeCount; i++)
        {
            _incoming[i].Clear();
            _outgoing[i].Clear();
        }
        Array.Clear(_balances);
        Array.Clear(_supplies);
        Array.Clear(_withdrawals);
        Array.Clear(_signs);
        Array.Clear(_arcRates);

        for (int i = 0; i < _signs.Length; i++)
        {
            var arc = graph.Arcs[i];
            int from = Starts[i];
            int to = Ends[i];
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
                    _balances[from].Add(-rate, active: true, isLoop: balancedLoop);
                    _balances[to].Add(endRate, active: true, isLoop: balancedLoop);
                    AddSource(from, -rate, _supplies, _withdrawals);
                    AddSource(to, endRate, _supplies, _withdrawals);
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
            _balances[from].Add(-mass, active, isLoop);
            _balances[to].Add(mass, active, isLoop);
            if (!active)
                continue;

            _arcRates[i] = rate;
            _signs[i] = Math.Sign(rate);
            _outgoing[from].Add(i);
            _incoming[to].Add(i);
        }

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
            _externalFlows[i] = active ? external : 0;
            _balances[i].Add(external, active);
            AddSource(i, _externalFlows[i], _supplies, _withdrawals);
            _supplyRates[i] = _supplies[i].Value;
            _withdrawalRates[i] = _withdrawals[i].Value;
            if (!double.IsFinite(_supplyRates[i]) || !double.IsFinite(_withdrawalRates[i]))
                throw new InvalidOperationException($"Узел {node.Id} имеет неконечный суммарный приток или отбор.");

            // В невязку трапеции предыдущий принятый слой входит с весом 1/2.
            double integratedTolerance = flows is null
                ? tolerance
                : 0.5 * tolerance + 0.5 * Math.Abs(flows.PreviousBalance(i));
            _tolerances[i] = integratedTolerance;
            _balances[i].Check(node.Id, integratedTolerance);
            if (flows is null && _incoming[i].Count == 0 && _supplyRates[i] <= 0 && (_outgoing[i].Count != 0 || _withdrawalRates[i] > 0))
                throw new InvalidOperationException($"Узел {node.Id} имеет массовый отток без притока.");
        }

        _components = _order.Build(_signs);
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
