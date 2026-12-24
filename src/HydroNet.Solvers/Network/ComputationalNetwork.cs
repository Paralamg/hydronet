using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Network;

namespace HydroNet.Solvers.Network;

/// <summary>Расчётное представление графа для МГГ: узлы графа, дополнительные узлы и арки с источником закона.</summary>
/// <remarks>
/// Узлы графа занимают индексы 0…<see cref="Graph"/>.Nodes.Count − 1 в порядке добавления, дополнительные узлы
/// следуют за ними. Арки нумеруются в порядке добавления. Граф при построении и расчёте не меняет топологию.
/// Давления абсолютные, Па; расход арки, кг/с, положителен от начала арки к концу; внешний расход узла
/// положителен при подаче в сеть.
/// </remarks>
internal sealed class ComputationalNetwork
{
    private readonly List<Node?> _graphNodes = [];
    private readonly List<bool> _known = [];
    private readonly List<double> _pressures = [];
    private readonly List<double> _externalFlows = [];
    private readonly Dictionary<Node, int> _graphIndices = [];
    private readonly List<Branch> _branches = [];
    private readonly List<double> _branchFlows = [];
    private readonly List<double> _branchOutletFlows = [];
    private readonly List<(long Id, IArcModel Model)> _modelArcs = [];
    private readonly List<ModelBranch> _modelBranches = [];
    private (Flow Inlet, Flow Outlet)[] _modelArcStates = [];
    private readonly List<SegmentedPipe> _pipes = [];
    private readonly List<SegmentedTwoPort> _steadyPipes = [];
    private readonly List<bool> _closed = [];
    private readonly List<(int Branch, IClosableArc Arc)> _closables = [];
    private readonly List<(int Branch, ICheckValveArc Arc)> _checkValves = [];
    private bool[] _savedCheckValves = [];

    private ComputationalNetwork(Graph graph) => Graph = graph;

    /// <summary>Граф, по которому построено представление.</summary>
    public Graph Graph { get; }

    /// <summary>Число расчётных узлов.</summary>
    public int NodeCount => _pressures.Count;

    /// <summary>Расчётные арки в порядке добавления.</summary>
    public IReadOnlyList<Branch> Branches => _branches;

    /// <summary>Модели дуг графа, чьи состояния концов использует представление, с идентификаторами дуг.</summary>
    internal List<(long Id, IArcModel Model)> ModelArcs => _modelArcs;

    /// <summary>Возвращает узел графа для расчётного узла или <see langword="null"/> для дополнительного узла.</summary>
    /// <param name="i">Индекс расчётного узла.</param>
    public Node? GraphNode(int i) => _graphNodes[i];

    /// <summary>Показывает, что давление узла задано.</summary>
    /// <param name="i">Индекс расчётного узла.</param>
    public bool IsPressureKnown(int i) => _known[i];

    /// <summary>Заданное или текущее давление узла, Па.</summary>
    /// <param name="i">Индекс расчётного узла.</param>
    public double Pressure(int i) => _pressures[i];

    /// <summary>
    /// Внешний расход узла, кг/с: заданный для узла со свободным давлением, реакция последнего успешного
    /// расчёта для узла с заданным давлением.
    /// </summary>
    /// <param name="i">Индекс расчётного узла.</param>
    public double ExternalFlow(int i) => _externalFlows[i];

    /// <summary>Текущий массовый расход в начале арки, кг/с.</summary>
    /// <param name="b">Индекс арки.</param>
    public double BranchFlow(int b) => _branchFlows[b];

    /// <summary>
    /// Текущий массовый расход в конце арки, кг/с; у арки с законом (<see cref="LawBranch"/>) равен
    /// <see cref="BranchFlow"/>.
    /// </summary>
    /// <param name="b">Индекс арки.</param>
    public double BranchOutletFlow(int b) => _branchOutletFlows[b];

    /// <summary>
    /// Показывает, что арка закрыта (<see cref="IClosableArc.IsClosed"/>) в режиме, запомненном при добавлении арки
    /// или последнем <see cref="RefreshClosures"/>.
    /// </summary>
    /// <param name="b">Индекс арки.</param>
    internal bool IsClosed(int b) => _closed[b];

    /// <summary>
    /// Версия режима закрытия арок: растёт при каждой смене режима в <see cref="RefreshClosures"/>. Структура
    /// узловой системы, построенная для этого представления и этой версии, действительна.
    /// </summary>
    internal long ClosureVersion { get; private set; }

    /// <summary>Перечитывает режим закрытия арок из их моделей <see cref="IClosableArc"/>.</summary>
    /// <remarks>
    /// Если режим хотя бы одной арки изменился, <see cref="ClosureVersion"/> увеличивается на единицу. Затраты O(K)
    /// для K арок с закрываемой моделью.
    /// </remarks>
    internal void RefreshClosures()
    {
        var changed = false;
        foreach (var (branch, arc) in _closables)
        {
            var closed = arc.IsClosed;
            if (closed == _closed[branch])
                continue;
            _closed[branch] = closed;
            changed = true;
        }

        if (changed)
            ClosureVersion++;
    }

    /// <summary>Обратные клапаны и индексы их арок в порядке добавления.</summary>
    internal IReadOnlyList<(int Branch, ICheckValveArc Arc)> CheckValves => _checkValves;

    /// <summary>Запоминает положение обратных клапанов в буфере сети; повторный вызов память не выделяет.</summary>
    internal void SaveCheckValves()
    {
        if (_savedCheckValves.Length != _checkValves.Count)
            _savedCheckValves = new bool[_checkValves.Count];
        for (var i = 0; i < _savedCheckValves.Length; i++)
            _savedCheckValves[i] = _checkValves[i].Arc.IsClosed;
    }

    /// <summary>Возвращает положение <see cref="SaveCheckValves"/> и перечитывает режим закрытия.</summary>
    internal void RestoreCheckValves()
    {
        if (_checkValves.Count == 0)
            return;
        for (var i = 0; i < _savedCheckValves.Length; i++)
            _checkValves[i].Arc.SetClosed(_savedCheckValves[i]);
        RefreshClosures();
    }

    /// <summary>Возвращает индекс расчётного узла для узла графа.</summary>
    /// <param name="node">Узел графа.</param>
    /// <exception cref="ArgumentException">Узел не принадлежит графу.</exception>
    public int GraphNodeIndex(Node node)
    {
        Guard.IsNotNull(node);
        return _graphIndices.TryGetValue(node, out var index)
            ? index
            : throw new ArgumentException($"Узел {node.Id} не принадлежит графу.", nameof(node));
    }

    /// <summary>Добавляет арку. Начальный расход — из <see cref="IArcModel.InletFlow"/> для <see cref="ModelBranch"/>, иначе ноль.</summary>
    /// <param name="branch">Арка между существующими расчётными узлами.</param>
    public void AddBranch(Branch branch) =>
        AddBranch(branch, branch is ModelBranch model ? model.Model.InletFlow.MassFlowRate : 0);

    /// <summary>Добавляет арку с заданным начальным расходом.</summary>
    /// <param name="branch">Арка между существующими расчётными узлами.</param>
    /// <param name="massFlowRate">Начальное приближение расхода от начала арки к концу, кг/с; проверяет решатель.</param>
    public void AddBranch(Branch branch, double massFlowRate) => AddBranch(branch, massFlowRate, massFlowRate);

    /// <summary>Добавляет арку с заданными начальными расходами концов.</summary>
    /// <param name="branch">Арка между существующими расчётными узлами.</param>
    /// <param name="inletFlow">Начальный расход в начале арки, кг/с.</param>
    /// <param name="outletFlow">Начальный расход в конце арки, кг/с; у арки с законом равен расходу в начале.</param>
    public void AddBranch(Branch branch, double inletFlow, double outletFlow)
    {
        Guard.IsNotNull(branch);
        Guard.IsTrue(branch is not LawBranch || inletFlow.Equals(outletFlow), nameof(outletFlow));
        Guard.IsInRange(branch.Start, 0, NodeCount);
        Guard.IsInRange(branch.End, 0, NodeCount);
        _branches.Add(branch);
        _branchFlows.Add(inletFlow);
        _branchOutletFlows.Add(outletFlow);
        var closable = branch is ModelBranch { Model: IClosableArc arc } ? arc : null;
        _closed.Add(closable?.IsClosed ?? false);
        if (closable is not null)
            _closables.Add((_branches.Count - 1, closable));
        if (closable is ICheckValveArc checkValve)
            _checkValves.Add((_branches.Count - 1, checkValve));
        if (branch is ModelBranch model)
        {
            _modelArcs.Add((model.ArcId, model.Model));
            _modelBranches.Add(model);
        }
    }

    /// <summary>
    /// Состояние сети, которое переживает шаг и служит начальным приближением следующего: давления и внешние расходы
    /// узлов, расходы ветвей и профили стационарных двухполюсников.
    /// </summary>
    internal sealed record State(double[] Pressures, double[] ExternalFlows, double[] BranchFlows,
        double[] BranchOutletFlows, (double[] Pressures, double[] Flows)[] SteadyPipes);

    internal State CaptureState() => new([.. _pressures], [.. _externalFlows], [.. _branchFlows],
        [.. _branchOutletFlows], [.. _steadyPipes.Select(pipe => pipe.SaveState())]);

    /// <summary>
    /// Снимает состояние в массивы <paramref name="state"/>, если их размеры совпадают с сетью, иначе — в новые.
    /// </summary>
    /// <returns>Заполненное состояние: <paramref name="state"/> или новое.</returns>
    /// <remarks>Без выделения памяти под узлы и ветви при повторном снимке; профили стационарных труб копируются.</remarks>
    internal State CaptureState(State? state)
    {
        if (state is null || state.Pressures.Length != _pressures.Count ||
            state.ExternalFlows.Length != _externalFlows.Count || state.BranchFlows.Length != _branchFlows.Count ||
            state.BranchOutletFlows.Length != _branchOutletFlows.Count || state.SteadyPipes.Length != _steadyPipes.Count)
            return CaptureState();
        _pressures.CopyTo(state.Pressures);
        _externalFlows.CopyTo(state.ExternalFlows);
        _branchFlows.CopyTo(state.BranchFlows);
        _branchOutletFlows.CopyTo(state.BranchOutletFlows);
        for (var i = 0; i < _steadyPipes.Count; i++)
            state.SteadyPipes[i] = _steadyPipes[i].SaveState();
        return state;
    }

    internal void RestoreState(State state)
    {
        Restore(_pressures, state.Pressures);
        Restore(_externalFlows, state.ExternalFlows);
        Restore(_branchFlows, state.BranchFlows);
        Restore(_branchOutletFlows, state.BranchOutletFlows);
        for (var i = 0; i < _steadyPipes.Count; i++)
            _steadyPipes[i].RestoreState(state.SteadyPipes[i]);

        static void Restore(List<double> target, double[] values)
        {
            for (var i = 0; i < values.Length; i++)
                target[i] = values[i];
        }
    }

    /// <summary>
    /// Снимает состояния концов моделей арок <see cref="ModelBranch"/> — единственных состояний графа, которые
    /// меняет узловой решатель во время итераций.
    /// </summary>
    /// <returns>Состояния в порядке арок в общем буфере сети: он действителен до следующего вызова.</returns>
    /// <remarks>
    /// Значения возвращает <see cref="RestoreModelArcStates"/>. Затраты O(K) для K арок с законом модели; повторный
    /// снимок не выделяет память.
    /// </remarks>
    internal (Flow Inlet, Flow Outlet)[] CaptureModelArcStates()
    {
        if (_modelArcStates.Length != _modelBranches.Count)
            _modelArcStates = new (Flow, Flow)[_modelBranches.Count];
        for (var i = 0; i < _modelArcStates.Length; i++)
            _modelArcStates[i] = (_modelBranches[i].Model.InletFlow, _modelBranches[i].Model.OutletFlow);
        return _modelArcStates;
    }

    /// <summary>
    /// Возвращает моделям арок <see cref="ModelBranch"/> состояния <see cref="CaptureModelArcStates"/>.
    /// </summary>
    internal void RestoreModelArcStates((Flow Inlet, Flow Outlet)[] states)
    {
        for (var i = 0; i < states.Length; i++)
        {
            var model = _modelBranches[i].Model;
            model.InletFlow = states[i].Inlet;
            model.OutletFlow = states[i].Outlet;
        }
    }

    /// <summary>Перечитывает заданные значения узлов графа из их моделей.</summary>
    /// <remarks>
    /// Узел с заданным давлением получает давление из <see cref="INodeModel.Flow"/>, узел с заданным расходом —
    /// внешний расход оттуда же. Текущие давления свободных узлов и реакции не меняются. Значения проверяет
    /// решатель. Сначала проверяются типы границ всех узлов, поэтому при исключении представление не меняется.
    /// Затраты O(N) для N узлов графа.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// У узла графа нет модели или тип границы отличается от типа при построении: смена типа меняет систему.
    /// </exception>
    public void RefreshBoundaries()
    {
        var count = Graph.Nodes.Count;
        for (var i = 0; i < count; i++)
        {
            var node = _graphNodes[i]!;
            var model = node.Model
                        ?? throw new InvalidOperationException($"У узла {node.Id} отсутствует расчётная модель.");
            var known = model.BorderType switch
            {
                NodeBorderType.Pressure => true,
                NodeBorderType.MassFlowRate => false,
                _ => (bool?)null
            };
            if (known != _known[i])
                throw new InvalidOperationException(
                    $"У узла {node.Id} изменился тип граничного условия; он задаётся при построении и не меняется.");
        }

        for (var i = 0; i < count; i++)
        {
            var flow = _graphNodes[i]!.Model!.Flow;
            if (_known[i])
                _pressures[i] = flow.Pressure;
            else
                _externalFlows[i] = flow.MassFlowRate;
        }
    }

    /// <summary>Создаёт представление из узлов графа без арок.</summary>
    /// <param name="graph">Граф с моделями у всех узлов и дуг.</param>
    /// <remarks>
    /// Для узла с заданным давлением давление берётся из <see cref="INodeModel.Flow"/>, для узла с заданным
    /// расходом — давление из <see cref="INodeModel.CalcFlow"/> и расход из <see cref="INodeModel.Flow"/>.
    /// Значения проверяет решатель. Затраты O(N + M).
    /// </remarks>
    /// <exception cref="ArgumentException">У узла или дуги нет модели либо тип граничного условия неизвестен.</exception>
    public static ComputationalNetwork Create(Graph graph)
    {
        Guard.IsNotNull(graph);
        var network = new ComputationalNetwork(graph);
        foreach (var node in graph.Nodes)
        {
            var model = node.Model
                        ?? throw new ArgumentException($"У узла {node.Id} отсутствует расчётная модель.", nameof(graph));
            var known = model.BorderType switch
            {
                NodeBorderType.Pressure => true,
                NodeBorderType.MassFlowRate => false,
                _ => throw new ArgumentException($"У узла {node.Id} неизвестный тип граничного условия.", nameof(graph))
            };
            network._graphIndices.Add(node, network.NodeCount);
            network.AddNode(node, known, known ? model.Flow.Pressure : model.CalcFlow.Pressure,
                known ? 0 : model.Flow.MassFlowRate);
        }

        foreach (var arc in graph.Arcs)
            if (arc.Model is null)
                throw new ArgumentException($"У дуги {arc.Id} отсутствует расчётная модель.", nameof(graph));

        return network;
    }

    /// <summary>Строит стационарное представление: трубы <see cref="ISegmentedArc"/> становятся двухполюсниками.</summary>
    /// <param name="graph">Граф с моделями у всех узлов и дуг.</param>
    /// <remarks>
    /// Труба из N > 1 сегментов даёт одну арку <see cref="TwoPortBranch"/> с <see cref="SegmentedTwoPort"/>, труба из
    /// одного сегмента — арку <see cref="SegmentBranch"/>; внутренних узлов нет. Остальные дуги дают
    /// <see cref="ModelBranch"/>. Начальные давления
    /// внутренних точек и расходы сегментов берутся из профиля трубы, если он задан, иначе давления линейно
    /// интерполируются между начальными давлениями концевых узлов, а расход равен расходу
    /// <see cref="IArcModel.InletFlow"/>. Затраты O(N + M + S) для S сегментов.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// У узла или дуги нет модели, тип граничного условия неизвестен или модель дуги не поддерживает
    /// ни <see cref="ISegmentedArc"/>, ни <see cref="IHydraulicSolver"/>.
    /// </exception>
    /// <param name="graph">Граф.</param>
    /// <param name="overrides">
    /// Стационарные представления дуг по Id, которые заменяют их стационарные расчётные трубы (например, сегменты
    /// волновой сетки для начального равновесия), или <see langword="null"/>.
    /// </param>
    /// <param name="batchWaves">Дуги с независимо проверенным заполнением волновых сегментов.</param>
    public static ComputationalNetwork BuildSteady(Graph graph, IReadOnlyDictionary<long, ISegmentedArc>? overrides = null,
        IReadOnlyDictionary<long, IWaveBatchArc>? batchWaves = null)
    {
        var network = Create(graph);
        foreach (var arc in graph.Arcs)
        {
            var start = network._graphIndices[arc.Start];
            var end = network._graphIndices[arc.End];
            var model = arc.Model!;
            if (overrides is not null && overrides.TryGetValue(arc.Id, out var view))
                network.AddSegments(arc.Id, model, view, start, end, usesEndFluid: batchWaves?.ContainsKey(arc.Id) != true);
            else if (PipeCalculations.For(model, CalculationKind.Steady) is ISegmentedArc pipe)
                network.AddSegments(arc.Id, model, pipe, start, end);
            else
                network.AddBranch(new ModelBranch(start, end, model));
        }

        return network;
    }

    /// <summary>
    /// Добавляет сегментированную трубу: из одного сегмента — аркой <see cref="SegmentBranch"/>, из нескольких —
    /// двухполюсником <see cref="SegmentedTwoPort"/>, который исключает внутренние точки сам.
    /// </summary>
    /// <param name="arcId">Идентификатор дуги трубы в графе.</param>
    /// <param name="model">Модель дуги трубы.</param>
    /// <param name="pipe">Сегменты той же модели.</param>
    /// <param name="start">Индекс расчётного узла начала трубы.</param>
    /// <param name="end">Индекс расчётного узла конца трубы.</param>
    /// <param name="usesEndFluid">Проверять единый состав концов. У волновой сетки каждый сегмент
    /// использует собственное проверенное заполнение.</param>
    /// <remarks>
    /// Начальные значения — как в <see cref="BuildSteady"/>. Узлов в узловой системе труба не добавляет. Результат
    /// пишет <see cref="WriteResults"/> через <see cref="ISegmentedArc.SetSteadyProfile"/>. Затраты O(S).
    /// </remarks>
    public void AddSegments(long arcId, IArcModel model, ISegmentedArc pipe, int start, int end,
        bool usesEndFluid = true)
    {
        Guard.IsNotNull(model);
        Guard.IsNotNull(pipe);
        Guard.IsInRange(start, 0, NodeCount);
        Guard.IsInRange(end, 0, NodeCount);
        var count = pipe.SegmentCount;
        if (usesEndFluid)
            _modelArcs.Add((arcId, model));
        if (count > 1)
        {
            var element = new SegmentedTwoPort(arcId, model, pipe, _pressures[start], _pressures[end]);
            AddBranch(new TwoPortBranch(start, end, arcId, element), element.InletFlow, element.OutletFlow);
            _steadyPipes.Add(element);
            return;
        }

        var points = new int[count + 1];
        points[0] = start;
        points[count] = end;
        var (startPressure, endPressure) = (_pressures[start], _pressures[end]);
        for (var k = 1; k < count; k++)
        {
            var pressure = pipe.HasProfile
                ? pipe.GetPointPressure(k)
                : startPressure + (endPressure - startPressure) * k / count;
            points[k] = AddNode(null, known: false, pressure, 0);
        }

        var firstBranch = _branches.Count;
        for (var k = 0; k < count; k++)
        {
            var flow = pipe.HasProfile ? pipe.GetSegmentMassFlowRate(k) : model.InletFlow.MassFlowRate;
            AddBranch(new SegmentBranch(points[k], points[k + 1], arcId, pipe, k), flow);
        }

        _pipes.Add(new SegmentedPipe(model, pipe, points, firstBranch));
    }

    private int AddNode(Node? node, bool known, double pressure, double externalFlow)
    {
        _graphNodes.Add(node);
        _known.Add(known);
        _pressures.Add(pressure);
        _externalFlows.Add(externalFlow);
        return _pressures.Count - 1;
    }

    /// <summary>Сохраняет давление расчётного узла после успешного расчёта.</summary>
    internal void SetPressure(int i, double pressure) => _pressures[i] = pressure;

    /// <summary>Сохраняет внешний расход (реакцию) узла после успешного расчёта.</summary>
    internal void SetExternalFlow(int i, double flow) => _externalFlows[i] = flow;

    /// <summary>Сохраняет расходы концов арки после успешного расчёта.</summary>
    internal void SetBranchFlows(int b, double inletFlow, double outletFlow)
    {
        _branchFlows[b] = inletFlow;
        _branchOutletFlows[b] = outletFlow;
    }

    /// <summary>Записывает результат расчёта в модели графа.</summary>
    /// <remarks>
    /// Узлы графа получают давление и внешний расход в <see cref="INodeModel.CalcFlow"/>, модели
    /// <see cref="ModelBranch"/> — давления концов и расход, трубы <see cref="ISegmentedArc"/> — профиль через
    /// <see cref="ISegmentedArc.SetSteadyProfile"/> и концевые состояния: давления крайних точек и расход
    /// первого сегмента на обоих концах. Внутренние узлы труб и <see cref="TwoPortBranch"/> никуда не пишутся:
    /// двухполюсник пишет концы своей модели сам в <see cref="ITwoPortArc.CompleteStep"/>.
    /// При отказе модели принять результат вызывающий решатель восстанавливает граф. Затраты O(N + M + S).
    /// </remarks>
    public void WriteResults()
    {
        for (var i = 0; i < Graph.Nodes.Count; i++)
        {
            var model = _graphNodes[i]!.Model!;
            model.CalcFlow = model.CalcFlow with { Pressure = _pressures[i], MassFlowRate = _externalFlows[i] };
        }

        for (var b = 0; b < _branches.Count; b++)
            if (_branches[b] is ModelBranch branch)
                branch.Write(_pressures[branch.Start], _pressures[branch.End], _branchFlows[b]);

        foreach (var pipe in _pipes)
        {
            var count = pipe.Points.Length - 1;
            var pressures = new double[count + 1];
            var flows = new double[count];
            for (var k = 0; k <= count; k++)
                pressures[k] = _pressures[pipe.Points[k]];
            for (var k = 0; k < count; k++)
                flows[k] = _branchFlows[pipe.FirstBranch + k];
            pipe.Segments.SetSteadyProfile(pressures, flows);

            // Ends share one flow: transport and diagnostics require equal end rates on an arc.
            pipe.Model.InletFlow = pipe.Model.InletFlow with { Pressure = pressures[0], MassFlowRate = flows[0] };
            pipe.Model.OutletFlow = pipe.Model.OutletFlow with { Pressure = pressures[count], MassFlowRate = flows[0] };
        }

        foreach (var pipe in _steadyPipes)
            pipe.WriteProfile();
    }

    private sealed record SegmentedPipe(IArcModel Model, ISegmentedArc Segments, int[] Points, int FirstBranch);
}
