using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using HydroNet.Solvers.Transport;

namespace HydroNet.Solvers.Dynamic;

/// <summary>
/// Владеет временем и принятым состоянием нестационарного расчёта сети и выполняет атомарный шаг пользователя.
/// </summary>
/// <remarks>
/// Для описания трубы <see cref="IPipeArc"/> решатель создаёт в <see cref="Initialize"/> расчётную трубу
/// (<see cref="IPipeArc.CreateCalculation"/> с <see cref="CalculationKind.Wave"/>). Волновые расчётные трубы
/// (<see cref="IWaveArc"/>) строят собственные сетки под общий внутренний шаг <see cref="TimeStep"/> = 1/k с:
/// ячейки метода характеристик длиной cΔt (Cr = 1) и сегмент Прейсмана для остатка или короткой трубы. k —
/// наименьшее целое, при котором ячейка самой быстрой трубы не длиннее <see cref="WaveOptions.MaxSegmentLength"/>.
/// Узловому решателю волновая труба видна двухполюсником с линейным законом концов (<see cref="WaveEnds"/>);
/// другие элементы <see cref="ITwoPortArc"/> входят своей линеаризацией концов, стационарная расчётная труба
/// <see cref="ISegmentedArc"/> — своими сегментами, остальные дуги — своим стационарным законом. Расчётное
/// представление строится один раз в <see cref="Initialize"/>; между шагами можно менять заданные значения
/// узлов, сопротивление клапана, закрытие задвижки (<see cref="IClosableArc.IsClosed"/>) и частоту насоса, но не
/// тип границы и не топологию. При наличии <see cref="IWaveBatchArc"/> каждый внутренний шаг переносит партии,
/// смешивает потоки в узлах и обновляет состав и температуру на активных концах дуг. Перенос неоднородной
/// среды через дугу без модели партий требует равных средних массовых расходов на её концах за внутренний шаг.
/// Давления абсолютные, Па. Массовый расход, кг/с, положителен от начала дуги к концу.
/// Один экземпляр предназначен для последовательных вызовов.
/// <para>
/// Стационарный расчёт графа после <see cref="Initialize"/> (<see cref="StaticSolver.Solve"/> или
/// <see cref="HydraulicSolver.Solve(Graph, HydraulicOptions?, CancellationToken)"/>) записывает описанию трубы новый
/// стационарный профиль, и волновая расчётная труба этого решателя перестаёт быть источником профиля: это новое
/// начальное состояние, и <see cref="Step"/> бросает <see cref="InvalidOperationException"/> до повторного
/// <see cref="Initialize"/>. При отказе стационарного расчёта прежний источник профиля восстанавливается,
/// если стационарная расчётная труба реализует <see cref="IRestorableArc"/>.
/// </para>
/// </remarks>
public sealed class DynamicSolver
{
    /// <summary>Относительный допуск кратности шага пользователя внутреннему шагу.</summary>
    private const double MultipleTolerance = 1e-9;

    private readonly HydraulicSolver _hydraulic;
    private Dictionary<long, IWaveBatchArc> _batchWaves = [];

    /// <summary>Снимок партий дуги по её ID за время O(числа сегментов + числа партий).</summary>
    public WaveBatchProfile GetBatchProfile(long arcId) =>
        _batchWaves.TryGetValue(arcId, out var wave) ? wave.GetBatchProfile()
            : throw new ArgumentException($"Нет волновой дуги с партиями {arcId}.", nameof(arcId));

    private Graph? _graph;
    private WaveTransport? _transport;
    private ComputationalNetwork? _network;
    private WaveTwoPort[] _waves = [];
    private ITwoPortArc[] _ports = [];
    private WavePreparationPlan? _preparation;
    internal int PreparationBoundaryCount => _preparation?.BoundaryCount ?? 0;
    private WaveGrid[] _grids = [];
    private IRestorableArc[] _restorables = [];
    // Rollback buffers of the user step, reused by every Step of one initialization.
    private GraphSnapshot? _snapshot;
    private ComputationalNetwork.State? _state;
    private object[] _saved = [];
    private double _waveSpeedTolerance;
    private int _nodeCount;
    private int _arcCount;

    /// <summary>Создаёт решатель шагов по времени.</summary>
    /// <param name="hydraulic">Узловой решатель МГГ для каждого шага.</param>
    public DynamicSolver(HydraulicSolver hydraulic)
    {
        Guard.IsNotNull(hydraulic);
        _hydraulic = hydraulic;
    }

    /// <summary>Время принятого состояния, с. Растёт только после успешного <see cref="Step"/>.</summary>
    public double Time { get; private set; }

    /// <summary>
    /// Внутренний шаг Δt = 1/k с, на который построены сетки волновых труб; 1, если волновых труб нет. Шаг
    /// пользователя должен быть ему кратен.
    /// </summary>
    public double TimeStep { get; private set; } = 1;

    /// <summary>Сетки волновых труб последнего <see cref="Initialize"/> в порядке дуг графа.</summary>
    public IReadOnlyList<WaveGrid> Grids => _grids;

    /// <summary>
    /// Строит сетки волновых труб под общий внутренний шаг и расчётное представление сети.
    /// </summary>
    /// <param name="graph">
    /// Граф после успешного стационарного расчёта (<see cref="StaticSolver.Solve"/> или
    /// <see cref="HydraulicSolver.Solve(Graph, HydraulicOptions?, CancellationToken)"/>) либо после шагов прежней
    /// инициализации: модели у всех узлов и дуг, профиль у каждой волновой трубы.
    /// </param>
    /// <param name="options">Параметры волнового расчёта.</param>
    /// <param name="time">Начальное время, с.</param>
    /// <remarks>
    /// Порядок: скорость волны c каждой волновой трубы по профилю её описания; Δt = 1/k с по c_max и
    /// <see cref="WaveOptions.MaxSegmentLength"/>; сетки, замороженные свойства и перенос профиля на сетки;
    /// расчётное представление; активация труб. Запоминает число узлов и дуг графа: <see cref="Step"/> после их
    /// изменения отклоняется до повторной инициализации. При исключении решатель остаётся неинициализированным, а
    /// описания труб — прежними. При продолжении на прежней сетке сохраняются проекция партий и замороженные
    /// свойства. При смене сетки плотности согласуются с составом при фиксированных массах партий и давлениях
    /// за несколько проходов. Каждый проход линеен по числу сегментов и партий при фиксированном числе компонентов.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Граф пуст, время неконечно, опции недопустимы, у узла или дуги нет модели, тип граничного условия неизвестен
    /// или модель дуги не поддерживает ни <see cref="ISegmentedArc"/>, ни <see cref="IHydraulicSolver"/>, или
    /// <see cref="ITwoPortArc"/>-модель дуги не реализует <see cref="IRestorableArc"/>. Также при стационарном
    /// пересчёте начального профиля на волновых сетках в компоненте, оставшейся после исключения закрытых задвижек,
    /// нет заданного давления.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// У волновой дуги нет профиля, состава или допустимой волновой модели либо не удалось согласовать
    /// состав и плотности при смене сетки.
    /// </exception>
    public void Initialize(Graph graph, WaveOptions options, double time = 0)
    {
        Reset();
        Guard.IsNotNull(options);
        Guard.IsTrue(double.IsFinite(options.MaxSegmentLength) && options.MaxSegmentLength > 0, nameof(options));
        Initialize(graph, options, time, maxWaveSpeed => WaveTimeStep.Choose(maxWaveSpeed, options.MaxSegmentLength).TimeStep);
    }

    /// <summary>
    /// Инициализирует расчёт с заданным внутренним шагом вместо выбора по <see cref="WaveOptions.MaxSegmentLength"/>:
    /// для тестов и эталонов, которым нужна определённая сетка (например, ячейки, совпадающие с сегментами геометрии).
    /// </summary>
    /// <param name="graph">Граф, как у <see cref="Initialize(Graph, WaveOptions, double)"/>.</param>
    /// <param name="timeStep">Внутренний шаг Δt, с, положительный и конечный.</param>
    /// <param name="time">Начальное время, с.</param>
    internal void InitializeWithTimeStep(Graph graph, double timeStep, double time = 0)
    {
        Reset();
        Guard.IsTrue(double.IsFinite(timeStep) && timeStep > 0, nameof(timeStep));
        Initialize(graph, new WaveOptions { MaxSegmentLength = double.MaxValue }, time, _ => timeStep);
    }

    private void Initialize(Graph graph, WaveOptions options, double time, Func<double, double> chooseTimeStep)
    {
        Guard.IsNotNull(graph);
        Guard.IsTrue(double.IsFinite(time), nameof(time));
        Guard.IsTrue(double.IsFinite(options.WaveSpeedTolerance) && options.WaveSpeedTolerance >= 0, nameof(options));
        Guard.IsGreaterThanOrEqualTo(options.MaxDegreeOfParallelism, 0);
        Guard.IsNotNull(options.Hydraulic, nameof(options));
        HydraulicSolver.ValidateOptions(options.Hydraulic);
        Guard.IsGreaterThan(graph.Nodes.Count, 0, nameof(graph));

        Guard.IsNotNull(options.InitialBatches);
        Guard.IsNotNull(options.BatchTolerance);
        var tolerance = options.BatchTolerance;
        Guard.IsTrue(double.IsFinite(tolerance.Fraction) && tolerance.Fraction >= 0, nameof(options));
        Guard.IsTrue(double.IsFinite(tolerance.Temperature) && tolerance.Temperature >= 0, nameof(options));
        var batchWaves = new Dictionary<long, IWaveBatchArc>();
        var calculations = new object[graph.Arcs.Count];
        var maxWaveSpeed = 0.0;
        var maxFrozenSpeed = 0.0;
        var previousGrids = new List<(double TimeStep, double WaveSpeed)>();
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model ?? throw new ArgumentException($"У дуги {arc.Id} нет модели.", nameof(graph));
            var calculation = PipeCalculations.For(model, CalculationKind.Wave);
            if (calculation is IWaveArc { IsWave: true } wave)
            {
                if (model is IPipeArc { HasProfile: false } or ISegmentedArc { HasProfile: false })
                    throw new InvalidOperationException($"У волновой дуги {arc.Id} нет профиля.");
                if (wave is IWaveBatchArc batches)
                {
                    batchWaves.Add(arc.Id, batches);
                    var flow = model.InletFlow;
                    if (model is not IPipeArc { HasWaveProfile: true })
                    {
                        if (flow.MassFlowRate < 0)
                            flow = model.OutletFlow;
                        else if (flow.MassFlowRate == 0 && arc.Start.Model is { } start)
                            flow = start.CalcFlow;
                    }
                    var fallback = flow.Mixture is null ? null : new WaveFluid(flow.Mixture, flow.Temperature);
                    batches.ConfigureBatches(options.InitialBatches.GetValueOrDefault(arc.Id), fallback, tolerance);
                }
                var speed = wave.EstimateWaveSpeed();
                maxWaveSpeed = Math.Max(maxWaveSpeed, speed);
                var previous = (wave as IWaveBatchArc)?.PreviousGrid;
                if (previous is { } grid)
                    previousGrids.Add(grid);
                maxFrozenSpeed = Math.Max(maxFrozenSpeed, previous?.WaveSpeed ?? speed);
            }
            else if (calculation is ITwoPortArc and not IRestorableArc)
                throw new ArgumentException(
                    $"Двухполюсник дуги {arc.Id} не реализует IRestorableArc: шаг пользователя нельзя откатить.",
                    nameof(graph));
            calculations[i] = calculation;
        }
        foreach (var (id, fill) in options.InitialBatches)
        {
            Guard.IsNotNull(fill);
            if (!batchWaves.ContainsKey(id))
                throw new ArgumentException($"Нет волновой дуги с партиями {id}.", nameof(options));
        }
        var timeStep = maxWaveSpeed > 0 ? chooseTimeStep(maxWaveSpeed) : 1;
        if (previousGrids.Count > 0)
        {
            var frozenStep = chooseTimeStep(maxFrozenSpeed);
            if (previousGrids.All(grid => grid.TimeStep == frozenStep))
                timeStep = frozenStep;
            // The new step may coincide with a previous grid whose frozen speed is higher.
            else if (previousGrids.Any(grid => grid.TimeStep == timeStep && chooseTimeStep(grid.WaveSpeed) < timeStep))
                timeStep = frozenStep;
        }

        var grids = new List<WaveGrid>();
        var views = new Dictionary<long, ISegmentedArc>();
        var hasWaveProfile = false;
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            if (calculations[i] is not IWaveArc { IsWave: true } wave)
                continue;
            hasWaveProfile |= graph.Arcs[i].Model is IPipeArc { HasWaveProfile: true };
            grids.Add(wave.Build(timeStep));
            views.Add(graph.Arcs[i].Id, wave.SteadyView);
        }

        // A later refinement may fail after a successful steady solve has already written graph flows.
        var snapshot = views.Count > 0 && !hasWaveProfile ? GraphSnapshot.Capture(graph) : null;
        try
        {
            for (var pass = 1; ; pass++)
            {
                if (snapshot is not null)
                {
                    var steady = ComputationalNetwork.BuildSteady(graph, views, batchWaves);
                    _hydraulic.Solve(steady, options.Hydraulic, CancellationToken.None, writeSteadyResults: true);
                }
                foreach (var wave in batchWaves.Values)
                    wave.FinishInitialization();
                var changed = batchWaves.FirstOrDefault(pair => pair.Value.RequiresSteadyRefresh);
                if (snapshot is null || changed.Value is null)
                    break;
                if (pass == 20)
                    throw new InvalidOperationException($"Не согласованы свойства сегментов дуги {changed.Key} за 20 проходов.");
            }
        }
        catch
        {
            snapshot?.Restore(graph);
            throw;
        }

        var network = ComputationalNetwork.Create(graph);
        var waves = new List<WaveTwoPort>();
        var ports = new List<ITwoPortArc>();
        for (var i = 0; i < graph.Arcs.Count; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model!;
            var start = network.GraphNodeIndex(arc.Start);
            var end = network.GraphNodeIndex(arc.End);
            var calculation = calculations[i];
            ITwoPortArc? port = null;
            if (calculation is IWaveArc { IsWave: true } wave)
            {
                var adapter = new WaveTwoPort(model, wave);
                waves.Add(adapter);
                port = adapter;
            }
            else if (calculation is ITwoPortArc element)
                port = element;

            if (port is not null)
            {
                network.AddBranch(new TwoPortBranch(start, end, arc.Id, port),
                    model.InletFlow.MassFlowRate, model.OutletFlow.MassFlowRate);
                ports.Add(port);
            }
            else if (calculation is ISegmentedArc pipe)
                network.AddSegments(arc.Id, model, pipe, start, end);
            else
                network.AddBranch(new ModelBranch(start, end, model));
        }

        var portArray = ports.ToArray();
        var gridArray = grids.ToArray();
        var preparation = WavePreparationPlan.Build(portArray, gridArray, options.MaxDegreeOfParallelism);

        // The network is complete and valid before any pipe description changes its profile source.
        foreach (var wave in waves)
            wave.Wave.Activate();
        _batchWaves = batchWaves;
        _transport = batchWaves.Count == 0 ? null : new WaveTransport(graph, batchWaves);
        _graph = graph;
        _network = network;
        _waves = [.. waves];
        _ports = portArray;
        _grids = gridArray;
        _preparation = preparation;
        _restorables = [.. ports.OfType<IRestorableArc>()];
        (_snapshot, _state, _saved) = (null, null, new object[_restorables.Length]);
        _waveSpeedTolerance = options.WaveSpeedTolerance;
        WaveSpeedWarnings = [];
        _nodeCount = graph.Nodes.Count;
        _arcCount = graph.Arcs.Count;
        TimeStep = timeStep;
        Time = time;
    }

    /// <summary>Продвигает принятое состояние ровно на шаг пользователя.</summary>
    /// <param name="timeStep">
    /// Шаг пользователя T, с: положительный, конечный и кратный <see cref="TimeStep"/> (любое целое число секунд
    /// кратно). Если волновых труб нет, допустим любой положительный шаг. По умолчанию 1 с.
    /// </param>
    /// <param name="options">Допуски МГГ. Если не заданы, используются <see cref="HydraulicOptions"/> по умолчанию.</param>
    /// <param name="token">Токен отмены шага.</param>
    /// <remarks>
    /// Шаг пользователя делится на m = T/Δt внутренних шагов. Границы узлов и режим закрытия задвижек
    /// (<see cref="IClosableArc.IsClosed"/>) перечитываются один раз в начале и постоянны на всех внутренних шагах:
    /// быстрые события (закрытие крана, останов насоса) нужно проходить мелким шагом пользователя. При смене режима
    /// закрытия узловой решатель перестраивает шаблон и разбиение на блоки за O(N + M log M); сетки и профили
    /// волновых труб сохраняются. Закрытая задвижка получает 0 кг/с на обоих концах. Часть сети, отсечённая
    /// закрытыми задвижками, решается по своим уравнениям, если в ней есть заданное давление или волновая труба.
    /// В отсечённой группе без них сумма заданных расходов с учётом знаков должна укладываться в
    /// <see cref="HydraulicOptions.FlowRateAccuracy"/>, кг/с, и тогда давление её узла графа с наименьшим Id
    /// сохраняется на уровне принятого слоя, а остальные давления и расходы определяет МГГ; тип границы и заданный
    /// расход этого узла не меняются. Совместимость проверяется на каждом шаге; дисбаланс в пределах допуска
    /// остаётся невязкой баланса этого узла, и при дисбалансе, близком к допуску, МГГ может не сойтись с
    /// <see cref="InvalidOperationException"/> вместо <see cref="ArgumentException"/>. Опорой считается только
    /// волновая труба: пользовательский <see cref="ITwoPortArc"/> с накоплением массы не освобождает отсечённую
    /// группу от временной опоры и проверки баланса заданных расходов. Компонента без заданного давления
    /// и волновых труб, не отсечённая закрытой задвижкой, по-прежнему недопустима. Внутренний шаг:
    /// <see cref="ITwoPortArc.BeginStep"/> всех двухполюсников (у волновых дуг — <see cref="IWaveArc.PrepareStep"/>
    /// или подготовка по диапазонам <see cref="IRangedWaveArc"/>); МГГ по представлению шага; <see cref="ITwoPortArc.CompleteStep"/>,
    /// запись узлов графа и остальных дуг. При наличии <see cref="IWaveBatchArc"/> по интегралам расходов
    /// снимаются выходы труб, смешиваются притоки узлов и заполняются входы. Изменения свойств ячеек
    /// действуют со следующего внутреннего шага. После последнего <see cref="Time"/> += T и пересчитывается
    /// <see cref="WaveSpeedWarnings"/>. Шаг атомарен: при исключении или отмене на любом внутреннем шаге принятые
    /// слои волновых труб, состояния двухполюсников (<see cref="IRestorableArc"/>), состояние сети, узлы и дуги графа
    /// и <see cref="Time"/> возвращаются к началу шага; режим закрытия задвижек остаётся заданным пользователем.
    /// Затраты — m раз подготовка O(S), итерации МГГ и перенос партий плюс снимок состояния O(N + M + S + B),
    /// где B — число партий во всех трубах. При неоднородном заполнении добавляются проекция O(S + B)
    /// при фиксированном числе компонентов и решение узлового смешения с учётом циклов.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Шаг неконечен, неположителен или не кратен <see cref="TimeStep"/> или больше int.MaxValue внутренних шагов.</exception>
    /// <exception cref="ArgumentException">
    /// Недопустимые допуски или граничные значения, отклонённые МГГ; компонента без заданного давления и волновых
    /// труб, не отсечённая закрытой задвижкой; несовместимый баланс отсечённой группы без заданного давления и
    /// волновых труб (в сообщении — Id её узлов и дисбаланс в кг/с).
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Решатель не инициализирован, граф изменил число узлов или дуг, у узла сменился тип границы, новый слой
    /// волновой дуги недопустим, МГГ не сошёлся или дал неконечные невязки. Также решатель считается
    /// неинициализированным после стационарного расчёта того же графа (см. примечания к классу).
    /// </exception>
    /// <exception cref="OperationCanceledException">Шаг отменён через <paramref name="token"/>.</exception>
    public void Step(double timeStep = 1, HydraulicOptions? options = null, CancellationToken token = default)
    {
        RequireInitialized();
        var network = _network!;
        if (!double.IsFinite(timeStep) || timeStep <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                "Шаг по времени должен быть положительным и конечным.");
        var (count, inner) = (1, timeStep);
        if (_waves.Length > 0)
        {
            var ratio = Math.Round(timeStep / TimeStep);
            if (ratio < 1 || Math.Abs(timeStep - ratio * TimeStep) > MultipleTolerance * timeStep)
                throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                    $"Шаг по времени должен быть кратен внутреннему шагу {TimeStep} с.");
            if (ratio > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                    $"Шаг по времени больше {int.MaxValue} внутренних шагов.");
            (count, inner) = ((int)ratio, TimeStep);
        }
        options ??= new HydraulicOptions();
        HydraulicSolver.ValidateOptions(options);
        token.ThrowIfCancellationRequested();

        // The user step is atomic: everything that survives an inner step is saved here and restored on any failure.
        if (_snapshot is null)
            _snapshot = GraphSnapshot.Capture(_graph!);
        else
            _snapshot.Recapture(_graph!);
        var graph = _snapshot;
        var state = _state = network.CaptureState(_state);
        foreach (var wave in _waves)
            wave.Wave.SaveLayer();
        var saved = _saved;
        for (var i = 0; i < _restorables.Length; i++)
            saved[i] = _restorables[i].SaveAcceptedState();
        WaveSpeedWarning[] warnings;
        try
        {
            network.RefreshBoundaries();
            network.RefreshClosures();
            _transport?.BeginUserStep();
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                _transport?.Capture();
                _preparation!.BeginStep(inner, token);
                _hydraulic.Solve(network, options, token, dynamicStep: true);
                foreach (var port in _ports)
                    port.CompleteStep();
                network.WriteResults();
                _transport?.Complete(inner, options.FlowRateAccuracy, token);
            }

            warnings = CollectWarnings();
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            foreach (var wave in _waves)
                wave.Wave.RestoreLayer();
            for (var i = 0; i < _restorables.Length; i++)
                _restorables[i].RestoreAcceptedState(saved[i]);
            network.RestoreState(state);
            graph.Restore(_graph!);
            throw;
        }

        Time += timeStep;
        WaveSpeedWarnings = warnings;
    }

    private WaveSpeedWarning[] CollectWarnings()
    {
        List<WaveSpeedWarning>? warnings = null;
        for (var i = 0; i < _waves.Length; i++)
        {
            var grid = _grids[i];
            var current = _waves[i].Wave.CurrentWaveSpeed();
            if (Math.Abs(current - grid.WaveSpeed) > _waveSpeedTolerance * grid.WaveSpeed)
                (warnings ??= []).Add(new WaveSpeedWarning(grid.ArcId, grid.WaveSpeed, current));
        }
        return warnings is null ? [] : [.. warnings];
    }

    /// <summary>
    /// Трубы, у которых после последнего шага скорость волны при среднем давлении принятого слоя отличается от
    /// замороженной больше <see cref="WaveOptions.WaveSpeedTolerance"/>; пусто до первого шага.
    /// </summary>
    public IReadOnlyList<WaveSpeedWarning> WaveSpeedWarnings { get; private set; } = [];

    private void Reset()
    {
        _transport = null;
        _batchWaves.Clear();
        _graph = null;
        _network = null;
        _waves = [];
        _ports = [];
        _preparation = null;
        _grids = [];
        _restorables = [];
        (_snapshot, _state, _saved) = (null, null, []);
        WaveSpeedWarnings = [];
    }

    private void RequireInitialized()
    {
        if (_graph is null)
            throw new InvalidOperationException("Решатель не инициализирован: вызовите Initialize.");
        if (_graph.Nodes.Count != _nodeCount || _graph.Arcs.Count != _arcCount)
            throw new InvalidOperationException(
                "Число узлов или дуг графа изменилось после Initialize; инициализируйте решатель заново.");
    }
}
