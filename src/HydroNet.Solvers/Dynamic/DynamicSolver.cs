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
/// узлов, местные сопротивления, открытие задвижек (закрытие решатель видит через
/// <see cref="IClosableArc.IsClosed"/>) и частоту насоса, но не тип границы и не топологию. Их можно присвоить моделям
/// напрямую или передать списком действий в
/// <see cref="Step(double, IReadOnlyList{IModelAction}, HydraulicOptions?, CancellationToken)"/>. При наличии <see cref="IWaveBatchArc"/> каждый внутренний шаг переносит партии,
/// смешивает потоки в узлах и обновляет состав и температуру на активных концах дуг. Перенос неоднородной
/// среды через дугу без модели партий требует равных средних массовых расходов на её концах за внутренний шаг.
/// Давления абсолютные, Па. Массовый расход, кг/с, положителен от начала дуги к концу.
/// Один экземпляр предназначен для последовательных вызовов.
/// <para>
/// На каждом внутреннем шаге решатель продвигает управление дуг <see cref="ITimeDependentArc"/>, заново читает режим
/// закрытия и переключает обратные клапаны <see cref="ICheckValveArc"/>. При отказе шага пользователя возвращаются и
/// управление, и положения клапанов.
/// </para>
/// <para>
/// Стационарный расчёт графа после <see cref="Initialize"/> (<see cref="StaticSolver.Solve"/> или
/// <see cref="HydraulicSolver.Solve(Graph, HydraulicOptions?, CancellationToken)"/>) записывает описанию трубы новый
/// стационарный профиль, и волновая расчётная труба этого решателя перестаёт быть источником профиля: это новое
/// начальное состояние, и <see cref="Step(double, HydraulicOptions?, CancellationToken)"/> бросает <see cref="InvalidOperationException"/> до повторного
/// <see cref="Initialize"/>. При отказе стационарного расчёта прежний источник профиля восстанавливается,
/// если стационарная расчётная труба реализует <see cref="IRestorableArc"/>.
/// </para>
/// </remarks>
public sealed class DynamicSolver
{
    /// <summary>Относительный допуск кратности шага пользователя внутреннему шагу.</summary>
    private const double MultipleTolerance = 1e-9;

    private readonly HydraulicSolver _hydraulic;
    private Dictionary<long, IWaveBatchArc>? _batchWaves;

    /// <summary>Снимок партий дуги по её ID за время O(числа сегментов + числа партий).</summary>
    /// <exception cref="InvalidOperationException">Решатель не инициализирован или перенос партий отключён.</exception>
    /// <exception cref="ArgumentException">Нет волновой дуги с партиями с указанным идентификатором.</exception>
    public WaveBatchProfile GetBatchProfile(long arcId)
    {
        RequireInitialized();
        if (_batchWaves is null)
            throw new InvalidOperationException("Перенос партий отключён в параметрах расчёта.");
        return _batchWaves.TryGetValue(arcId, out var wave) ? wave.GetBatchProfile()
            : throw new ArgumentException($"Нет волновой дуги с партиями {arcId}.", nameof(arcId));
    }

    private Graph? _graph;
    private WaveTransport? _transport;
    private ComputationalNetwork? _network;
    private WaveTwoPort[] _waves = [];
    private ITwoPortArc[] _ports = [];
    private WavePreparationPlan? _preparation;
    internal int PreparationBoundaryCount => _preparation?.BoundaryCount ?? 0;
    private WaveGrid[] _grids = [];
    private IRestorableArc[] _restorables = [];
    private ITimeDependentArc[] _timeDependents = [];
    // Rollback buffers of the user step, reused by every Step of one initialization.
    private GraphSnapshot? _snapshot;
    private ComputationalNetwork.State? _state;
    private object[] _saved = [];
    private double _waveSpeedTolerance;
    private int _maxDegree;
    private int _nodeCount;
    private int _arcCount;

    /// <summary>Создаёт решатель шагов по времени.</summary>
    /// <param name="hydraulic">Узловой решатель МГГ для каждого шага.</param>
    public DynamicSolver(HydraulicSolver hydraulic)
    {
        Guard.IsNotNull(hydraulic);
        _hydraulic = hydraulic;
    }

    /// <summary>Время принятого состояния, с. Растёт только после успешного <see cref="Step(double, HydraulicOptions?, CancellationToken)"/>.</summary>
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
    /// расчётное представление; активация труб. Запоминает число узлов и дуг графа: <see cref="Step(double, HydraulicOptions?, CancellationToken)"/> после их
    /// изменения отклоняется до повторной инициализации. При исключении решатель остаётся неинициализированным, а
    /// описания труб — прежними. При включённом переносе на прежней сетке сохраняются проекция партий и замороженные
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
        var setup = DynamicSetup.Build(graph, options, _hydraulic, chooseTimeStep);
        _batchWaves = options.EnableBatchTracking ? setup.BatchWaves : null;
        _transport = setup.Transport;
        _graph = setup.Graph;
        _network = setup.Network;
        _waves = setup.Waves;
        _ports = setup.Ports;
        _grids = setup.Grids;
        _preparation = setup.Preparation;
        _restorables = setup.Restorables;
        _timeDependents = setup.TimeDependents;
        (_snapshot, _state, _saved) = (null, null, new object[_restorables.Length]);
        _waveSpeedTolerance = options.WaveSpeedTolerance;
        _maxDegree = options.MaxDegreeOfParallelism;
        WaveSpeedWarnings = [];
        _nodeCount = graph.Nodes.Count;
        _arcCount = graph.Arcs.Count;
        TimeStep = setup.TimeStep;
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
    /// Шаг пользователя делится на m = T/Δt внутренних шагов. Границы узлов и открытие задвижек
    /// постоянны на всех внутренних шагах: быстрое закрытие крана нужно проходить мелким шагом пользователя. Ход частоты
    /// насоса продвигается, а режим закрытия (<see cref="IClosableArc.IsClosed"/>) перечитывается на каждом внутреннем
    /// шаге, обратные клапаны переключаются внутри него. При смене режима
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
    /// запись узлов графа и остальных дуг. При включённом <see cref="WaveOptions.EnableBatchTracking"/> для дуг
    /// <see cref="IWaveBatchArc"/> по интегралам расходов
    /// снимаются выходы труб, смешиваются притоки узлов и заполняются входы. Изменения свойств ячеек
    /// действуют со следующего внутреннего шага. После последнего <see cref="Time"/> += T и пересчитывается
    /// <see cref="WaveSpeedWarnings"/>. Шаг атомарен: при исключении или отмене на любом внутреннем шаге принятые
    /// слои волновых труб, состояния двухполюсников (<see cref="IRestorableArc"/>), состояние сети, узлы и дуги графа
    /// и <see cref="Time"/> возвращаются к началу шага; значения, присвоенные моделям напрямую, в том числе открытие
    /// задвижек, остаются заданными пользователем.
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
    public void Step(double timeStep = 1, HydraulicOptions? options = null, CancellationToken token = default) =>
        StepCore(timeStep, null, options, token);

    /// <summary>Применяет управляющие действия и продвигает принятое состояние ровно на шаг пользователя.</summary>
    /// <param name="timeStep">Шаг пользователя T, с; требования те же, что у шага без действий.</param>
    /// <param name="actions">Действия в порядке применения; для одной величины остаётся последнее.</param>
    /// <param name="options">Допуски МГГ. Если не заданы, используются <see cref="HydraulicOptions"/> по умолчанию.</param>
    /// <param name="token">Токен отмены шага.</param>
    /// <remarks>
    /// Действия применяются один раз в начале шага (<see cref="GraphExtensions.Apply"/>), действуют на всех его
    /// внутренних шагах и остаются в силе после него. При любом исключении или отмене вместе с расчётным состоянием
    /// возвращается и управление, изменённое этим списком; для повтора список нужно передать снова. Значения,
    /// присвоенные моделям напрямую до вызова, не откатываются. Остальное — как у
    /// <see cref="Step(double, HydraulicOptions?, CancellationToken)"/>; действия добавляют O(K) для K действий.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Список действий равен <see langword="null"/>.</exception>
    /// <exception cref="KeyNotFoundException">В графе нет узла или дуги с идентификатором действия.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Недопустимый шаг, как у шага без действий.</exception>
    /// <exception cref="ArgumentException">
    /// Действие неприменимо к своему объекту или его значение недопустимо, а также причины шага без действий.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Действие не вернуло обратное, а также причины шага без действий.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Шаг не выполнен или отменён, и часть обратных действий завершилась ошибкой: расчётное состояние возвращено,
    /// а управление — не полностью. Первым идёт исходное исключение.
    /// </exception>
    /// <exception cref="OperationCanceledException">Шаг отменён через <paramref name="token"/>.</exception>
    public void Step(double timeStep, IReadOnlyList<IModelAction> actions, HydraulicOptions? options = null,
        CancellationToken token = default)
    {
        Guard.IsNotNull(actions);
        StepCore(timeStep, actions, options, token);
    }

    private void StepCore(double timeStep, IReadOnlyList<IModelAction>? actions, HydraulicOptions? options,
        CancellationToken token)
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
        foreach (var arc in _timeDependents)
            arc.SaveTimeState();
        WaveSpeedWarning[] warnings;
        IReadOnlyList<IModelAction>? undo = null;
        try
        {
            if (actions is not null)
                undo = _graph!.Apply(actions);
            network.RefreshBoundaries();
            _transport?.BeginUserStep();
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                // The controls are taken at the end of the inner step; a ramp may close or open its arc.
                foreach (var arc in _timeDependents)
                    arc.Advance(inner);
                network.RefreshClosures();
                _transport?.Capture();
                _preparation!.BeginStep(inner, token);
                _hydraulic.Solve(network, options, token, dynamicStep: true, maxDegree: _maxDegree);
                foreach (var port in _ports)
                    port.CompleteStep();
                network.WriteResults();
                _transport?.Complete(inner, options.FlowRateAccuracy, token);
            }

            warnings = CollectWarnings();
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            foreach (var wave in _waves)
                wave.Wave.RestoreLayer();
            for (var i = 0; i < _restorables.Length; i++)
                _restorables[i].RestoreAcceptedState(saved[i]);
            network.RestoreState(state);
            graph.Restore(_graph!);
            // Before the undo: it returns the controls set directly or changed by the actions of this step.
            foreach (var arc in _timeDependents)
                arc.RestoreTimeState();
            if (undo is not null)
                _graph!.Rollback(undo, error);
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
        _batchWaves = null;
        _graph = null;
        _network = null;
        _waves = [];
        _ports = [];
        _preparation = null;
        _grids = [];
        _restorables = [];
        _timeDependents = [];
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
