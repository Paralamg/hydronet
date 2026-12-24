using System.Diagnostics;
using System.Runtime.ExceptionServices;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Network;
using HydroNet.Numerics;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Network;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Hydraulic;

/// <summary>Решает стационарную гидравлическую задачу методом глобального градиента.</summary>
/// <remarks>
/// Положение обратных клапанов <see cref="ICheckValveArc"/> находится вместе с решением: пока оно противоречит расходам
/// и давлениям, клапаны переключаются и расчёт повторяется, не больше 10 + 2K раз для K клапанов. При отказе расчёта
/// возвращается исходное положение.
/// </remarks>
public sealed class HydraulicSolver
{
    /// <summary>
    /// Строка узла среди узлов со свободным давлением или −1 для заданного давления, временной опоры и
    /// отсечённого тупикового узла, по индексу расчётного узла.
    /// </summary>
    private int[] _knownFlowRows = [];

    /// <summary>Счётчики и длительности стадий; по умолчанию выключены.</summary>
    internal HydraulicDiagnostics Diagnostics { get; } = new();

    /// <summary>Расчётное представление текущего вызова.</summary>
    private ComputationalNetwork? _network;

    /// <summary>
    /// Представление, для которого опоры компонент, шаблон, разложение и рабочие массивы построены и проверены;
    /// повторный расчёт того же представления в том же режиме их переиспользует.
    /// </summary>
    private ComputationalNetwork? _prepared;

    /// <summary>Версия режима закрытия (<see cref="ComputationalNetwork.ClosureVersion"/>) структуры <see cref="_prepared"/>.</summary>
    private long _preparedVersion;

    /// <summary>Структура <see cref="_prepared"/> построена для шага по времени.</summary>
    private bool _preparedDynamic;

    /// <summary>Опоры компонент структуры <see cref="_prepared"/>; <see langword="null"/> после прямого <see cref="Initialize"/>.</summary>
    private PressureComponents? _components;

    /// <summary>Временные опоры отсечённых групп в порядке <see cref="PressureComponents.References"/>.</summary>
    private int[] _references = [];

    /// <summary>
    /// Тупиковые ветви структуры <see cref="_prepared"/>; <see langword="null"/> после прямого <see cref="Initialize"/>.
    /// </summary>
    private DeadEnds? _deadEnds;

    /// <summary>
    /// Отсечённые арки тупиковых ветвей в порядке отсечения: арка, её индекс в расчётном представлении и отсечённый
    /// конец. В <see cref="Arcs"/> они не входят.
    /// </summary>
    private (Branch Arc, int Index, int Node)[] _peeled = [];

    /// <summary>
    /// Арки узловой системы в порядке добавления: все, кроме закрытых (<see cref="IClosableArc"/>) и отсечённых
    /// тупиковых (<see cref="DeadEnds"/>).
    /// </summary>
    private Branch[] Arcs { get; set; } = [];

    /// <summary>Индекс арки расчётного представления по индексу активной арки в <see cref="Arcs"/>.</summary>
    private int[] _activeIndices = [];

    /// <summary>Индексы закрытых арок расчётного представления в порядке возрастания.</summary>
    private int[] _closedIndices = [];

    /// <summary>
    /// Индексы обратных клапанов среди <see cref="Arcs"/> в порядке <see cref="ComputationalNetwork.CheckValves"/>;
    /// −1 у закрытых и отсечённых.
    /// </summary>
    private int[] _checkValves = [];

    /// <summary>Узел отсечён как тупиковый, по индексу расчётного узла.</summary>
    private bool[] _isPeeled = [];

    /// <summary>Узлы части сети, из-за которой отклонена структура или баланс; буфер <see cref="BeginPass"/>.</summary>
    private readonly List<int> _isolated = [];

    /// <summary>Индексы расчётных узлов со свободным давлением (строк МГГ) в порядке возрастания.</summary>
    private int[] NodesWithKnownFlow { get; set; } = [];

    /// <summary>Число расчётных узлов.</summary>
    private int NodesCount { get; set; }

    /// <summary>Число активных расчётных арок.</summary>
    private int ArcsCount => Arcs.Length;

    /// <summary>Число узлов с заданным расходом.</summary>
    private int NodesWithKnownFlowCount => NodesWithKnownFlow.Length;

    /// <summary>Вектор абсолютных давлений в Па в порядке расчётных узлов.</summary>
    private double[] NodesPressure { get; set; } = [];

    /// <summary>Вектор абсолютных давлений в Па в порядке <see cref="NodesWithKnownFlow"/>.</summary>
    private double[] NodePressureFromFlowRate { get; set; } = [];

    /// <summary>Вектор заданных массовых расходов в кг/с в порядке <see cref="NodesWithKnownFlow"/>. Подача в сеть положительна.</summary>
    private double[] NodeFlowRateFromFlowRate { get; set; } = [];

    /// <summary>Узловая система с шаблоном, построенным в <see cref="BuildStructure"/>.</summary>
    private NodalSystem? _system;

    /// <summary>Решатель узловой системы по независимым блокам шаблона.</summary>
    private SparseBlockSolver? _linearSolver;

    /// <summary>
    /// Линейный решатель построенной структуры ещё не вызывался: первое решение относится к стадии Structure.
    /// </summary>
    private bool _firstSolvePending;

    /// <summary>Текущие расходы в начале арок, кг/с.</summary>
    private double[] _inletFlows = [];

    /// <summary>Текущие расходы в конце арок, кг/с; у арок с законом равны расходам в начале.</summary>
    private double[] _outletFlows = [];

    /// <summary>Невязки и производные законов арок <see cref="LawBranch"/> текущей итерации.</summary>
    private ArcParameters[] _laws = [];

    /// <summary>Линеаризации концевых расходов всех арок текущей итерации.</summary>
    private PortLinearization[] _ports = [];

    /// <summary>
    /// Рабочие массивы итерации, созданные в <see cref="BindNodes"/> и <see cref="BuildStructure"/>: итерации МГГ
    /// памяти не выделяют. Небаланс <see cref="_balance"/> содержит строки МГГ, затем временные опоры.
    /// </summary>
    private double[] _balance = [], _rightSide = [], _pressureCorrection = [], _inletCorrection = [], _outletCorrection = [];

    /// <summary>Компенсированные суммы расходов по расчётным узлам; обнуляются перед каждым использованием.</summary>
    private CompensatedSum[] _sums = [];

    /// <summary>Реакции узлов последнего расчёта по индексу расчётного узла.</summary>
    private double[] _reactions = [];

    /// <summary>
    /// Решает стационарную гидравлическую задачу методом глобального градиента и записывает результат в модели графа.
    /// </summary>
    /// <param name="graph">Граф с расчётными моделями узлов и дуг.</param>
    /// <param name="options">Допуски и предел итераций. Если не заданы, используются <see cref="HydraulicOptions"/> по умолчанию.</param>
    /// <param name="token">Токен отмены расчёта.</param>
    /// <remarks>
    /// Граничные условия берутся из <see cref="INodeModel.Flow"/>, текущие давления в Па — из
    /// <see cref="INodeModel.CalcFlow"/>. Состав и температура на концах дуги должны совпадать.
    /// Для моделей со свойствами среды подготовьте состояния через <see cref="IGraphInitializer"/>
    /// или вручную с <see cref="Flow.Bind"/>.
    /// Массовый расход задаётся в кг/с и положителен от начала к концу дуги.
    /// Внешний расход положителен при подаче в сеть.
    /// В качестве приближений используются текущие давления узлов с заданным расходом и расходы в начале дуг.
    /// Производная невязки дуги по расходу должна быть ненулевой при любом расходе, включая нулевой: по ней строится
    /// проводимость дуги в линеаризации Ньютона.
    /// При двух заданных давлениях и нулевой невязке поправка не нужна.
    /// Закрытая дуга (<see cref="IClosableArc.IsClosed"/>) исключается из уравнений: оба её конца получают
    /// точно 0 кг/с и давления своих узлов. Каждая компонента, оставшаяся после исключения закрытых задвижек,
    /// должна содержать узел с заданным давлением.
    /// Тупиковые ветви — висячие поддеревья узлов с нулевым заданным расходом (<see cref="DeadEnds"/>), например
    /// резервная линия до закрытой задвижки, — исключаются из узловой системы: их арки получают точно 0 кг/с, а
    /// давления узлов после сходимости находятся из законов арок при нулевом расходе от корня ветви к листьям.
    /// Для сходимости проверяются невязки и поправки давлений и расходов.
    /// Каждая арка видна узловой системе как двухполюсник (<see cref="PortLinearization"/>): дуга с законом через
    /// адаптер ĝ = G − F/F_G, Y = −[F_нач, F_кон]/F_G, элемент <see cref="ITwoPortArc"/> — своей линеаризацией
    /// с исключёнными внутренними неизвестными. Блоки 2×2 вписываются прямо в CSR-шаблон узловой матрицы,
    /// построенный один раз. Узловая система решается по независимым блокам шаблона (<see cref="SparseBlockSolver"/>):
    /// блок из одного узла — делением, больший — разреженным LU с упорядочением и символьным анализом, выполненными
    /// один раз на расчёт.
    /// Труба <see cref="ISegmentedArc"/> из N > 1 сегментов — двухполюсник, который исключает свои N − 1 внутренних
    /// точек прогонкой за O(N) (точное дополнение Шура); размер узловой матрицы от N не зависит. Давления внутренних
    /// точек и расходы сегментов сохраняются как стационарный профиль через <see cref="ISegmentedArc.SetSteadyProfile"/>.
    /// Начальные значения внутренних точек берутся из прежнего профиля, если он задан.
    /// Концам трубы записываются давления крайних точек и расход первого сегмента.
    /// При отказе или отмене исходные расчётные состояния восстанавливаются, профиль не меняется.
    /// Описание трубы <see cref="IPipeArc"/> считается стационарной расчётной трубой. Если профиль описания —
    /// принятый слой волновой расчётной трубы (<see cref="IPipeArc.HasWaveProfile"/>), стационарный расчёт
    /// записывает описанию новый профиль, и волновая труба перестаёт быть замороженной: это новое
    /// начальное состояние, и <see cref="DynamicSolver.Step(double, HydraulicOptions?, CancellationToken)"/> бросает
    /// <see cref="InvalidOperationException"/> до повторного <see cref="DynamicSolver.Initialize"/>.
    /// Граф не меняет топологию. Один экземпляр решателя предназначен для последовательных вызовов.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Недопустимые допуски, модель дуги не поддерживает ни <see cref="ISegmentedArc"/>, ни <see cref="IHydraulicSolver"/>,
    /// у дуги или узла нет модели, в компоненте, оставшейся после исключения закрытых задвижек, нет заданного давления
    /// (в сообщении — Id её узлов), задан неконечный расход или неположительное давление, на концах дуги разные температуры или составы, состав не привязан к модели
    /// среды или несовместим с её каталогом.
    /// </exception>
    /// <exception cref="InvalidOperationException">Не удалось вычислить допустимую поправку или достичь заданной точности.</exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён через <paramref name="token"/>.</exception>
    public void Solve(Graph graph, HydraulicOptions? options = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        options ??= new HydraulicOptions();
        ValidateOptions(options);

        var network = ComputationalNetwork.BuildSteady(graph);
        Solve(network, options, token, writeSteadyResults: true);
    }

    /// <summary>Решает МГГ над расчётным представлением и сохраняет давления, расходы арок и реакции в нём.</summary>
    /// <param name="network">Расчётное представление; его граф не меняет топологию.</param>
    /// <param name="options">Допуски и предел итераций.</param>
    /// <param name="token">Токен отмены расчёта.</param>
    /// <param name="writeSteadyResults">
    /// Записать стационарное решение в граф с откатом при ошибке записи. На шаге по времени запись и откат
    /// всего графа выполняет <see cref="DynamicSolver"/>.
    /// </param>
    /// <param name="dynamicStep">
    /// Расчёт шага по времени (<see cref="DynamicSolver.Step(double, HydraulicOptions?, CancellationToken)"/>): компонента с волновой трубой решается без опоры, а
    /// группе без заданного давления и волновых труб, отсечённой закрытой аркой, назначается временная опора
    /// (см. примечания).
    /// </param>
    /// <param name="maxDegree">
    /// Предел потоков линейного решателя (<see cref="SparseBlockSolver.MaxDegreeOfParallelism"/>), 0 — автоматически.
    /// </param>
    /// <remarks>
    /// Алгоритм тот же, что у <see cref="Solve(Graph, HydraulicOptions?, CancellationToken)"/>. Во время итераций
    /// <see cref="ModelBranch"/> пишут состояния своих моделей; остальные состояния графа здесь не меняются. При
    /// ошибке или отмене состояния моделей <see cref="ModelBranch"/> восстанавливаются.
    /// Опоры компонент (<see cref="PressureComponents"/>), шаблон узловой матрицы, анализ блочного решателя и
    /// рабочие массивы строятся при первом расчёте представления и переиспользуются при повторных: итерации памяти
    /// не выделяют. При смене режима закрытия (<see cref="ComputationalNetwork.ClosureVersion"/>), вида расчёта
    /// или набора узлов с точно нулевым заданным расходом того же представления заново строятся активные арки,
    /// опоры, тупиковые ветви (<see cref="DeadEnds"/>), строки свободных давлений, шаблон, разбиение на блоки и
    /// рабочие массивы за O(N + M log M); набор нулевых расходов сверяется при каждом вызове за O(N). Тупиковые
    /// ветви ищутся после назначения временных опор: опора не отсекается, и её выбор по полной компоненте не
    /// меняется. На шаге по времени отсечение останавливается на волновой трубе. Временная опора исключена из
    /// строк МГГ: её давление — текущее давление узла в представлении (принятый слой), заданный расход не
    /// заменяется реакцией, а её итоговый
    /// баланс входит в критерий сходимости. Совместимость заданных расходов отсечённых групп проверяется при
    /// каждом вызове с допуском <see cref="HydraulicOptions.FlowRateAccuracy"/>; дисбаланс в пределах допуска остаётся
    /// невязкой строки временной опоры, и при дисбалансе, близком к допуску, МГГ может не сойтись с
    /// <see cref="InvalidOperationException"/> вместо <see cref="ArgumentException"/>. Опорой компоненты на шаге
    /// по времени служит только волновая труба (<see cref="WaveTwoPort"/>): двухполюсник с собственным
    /// накоплением массы в отсечённой группе её не заменяет, и группа получает временную опору и проверку
    /// баланса заданных расходов. Результат в граф пишет
    /// <see cref="ComputationalNetwork.WriteResults"/>; все проверки конечности выполнены здесь.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Компонента без опоры давления (в стационарном расчёте — без заданного давления, на шаге по времени — также
    /// без волновой трубы и не отсечённая закрытой аркой) или несовместимый баланс отсечённой группы на шаге по
    /// времени; остальные причины — как у <see cref="Solve(Graph, HydraulicOptions?, CancellationToken)"/>.
    /// </exception>
    internal void Solve(ComputationalNetwork network, HydraulicOptions options, CancellationToken token,
        bool writeSteadyResults = false, bool dynamicStep = false, int maxDegree = 0)
    {
        token.ThrowIfCancellationRequested();
        ValidateOptions(options);
        if (Diagnostics.Enabled)
            Diagnostics.Solves++;

        network.SaveCheckValves();
        CheckValveSwitching? switching = null;
        try
        {
            BeginPass(network, options, dynamicStep, maxDegree, ref switching);
        }
        catch
        {
            network.RestoreCheckValves();
            throw;
        }

        // Only ModelBranch arcs write graph states during iterations; nodes, profiles and two-ports are written
        // after a successful solve (WriteResults, CompleteStep).
        var whole = writeSteadyResults ? GraphSnapshot.Capture(network.Graph, includeWaveSources: true) : null;
        var original = whole is null ? network.CaptureModelArcStates() : [];

        try
        {
            for (var repeated = false; ; repeated = true)
            {
                SolveHydraulic(options, token, repeated);
                token.ThrowIfCancellationRequested();
                if (_checkValves.Length == 0)
                {
                    RequirePositivePressures();
                    RestoreDeadEnds(options)?.Throw();
                    break;
                }

                // A rejected mode may have non-physical pressures, so the valves are checked before them.
                if (FindCheckValveViolators(options) is not { } violators)
                {
                    RequirePositivePressures();
                    break;
                }

                (switching ??= new CheckValveSwitching(network)).Switch(violators);
                BeginPass(network, options, dynamicStep, maxDegree, ref switching);
            }

            var reactions = GetReactions();
            CommitResults(reactions);
            if (writeSteadyResults)
                network.WriteResults();
        }
        catch
        {
            network.RestoreCheckValves();
            if (whole is null)
                network.RestoreModelArcStates(original);
            else
                whole.Restore(network.Graph);
            throw;
        }
    }

    /// <summary>
    /// Готовит структуру для текущего режима закрытия и начальное приближение из принятого состояния представления.
    /// </summary>
    /// <remarks>
    /// Если часть сети осталась без опоры давления или её заданные расходы несовместимы, сначала проверяются другие
    /// положения обратных клапанов (<see cref="CheckValveSwitching.TryRecover"/>).
    /// </remarks>
    private void BeginPass(ComputationalNetwork network, HydraulicOptions options, bool dynamicStep, int maxDegree,
        ref CheckValveSwitching? switching)
    {
        while (true)
        {
            var cloning = false;
            try
            {
                _isolated.Clear();
                Prepare(network, dynamicStep);
                if (_linearSolver is not null)
                    _linearSolver.MaxDegreeOfParallelism = maxDegree;
                cloning = true;
                CloneConditionsFromNetwork();
                cloning = false;
                _components?.ValidateSupplies(network, options.FlowRateAccuracy, _isolated);
                return;
            }
            catch (ArgumentException error) when (!cloning && network.CheckValves.Count > 0)
            {
                switching ??= new CheckValveSwitching(network);
                if (switching.TryRecover(_isolated, options.FlowRateAccuracy))
                    continue;
                if (switching.ClosedValves() is not { Length: > 0 } closed)
                    throw;
                throw new ArgumentException($"{error.Message} При расчёте закрыты обратные клапаны {closed}.", error);
            }
        }
    }

    /// <summary>Строит структуру узловой системы, если она не соответствует представлению и его режиму.</summary>
    private void Prepare(ComputationalNetwork network, bool dynamicStep)
    {
        // The structure depends on the topology and the boundary types, which a network keeps for its whole life
        // (RefreshBoundaries rejects a changed type), on the closure mode and on the kind of solve. Repeated steps in
        // one mode reuse the template and the analysis; a new mode of the same network keeps the node arrays.
        // Dead ends also depend on which given flows are exactly zero, which a step may change.
        if (!ReferenceEquals(_prepared, network) || _preparedVersion != network.ClosureVersion ||
            _preparedDynamic != dynamicStep || !_deadEnds!.Matches(network))
        {
            var started = Timestamp();
            _prepared = null;
            if (!ReferenceEquals(_network, network))
                BindNodes(network);
            SelectBranches(network);
            var components = PressureComponents.Analyze(network, Arcs, _closedIndices, dynamicStep, _isolated);
            // After the references: a temporary reference is never peeled and keeps the choice of the full component.
            var deadEnds = DeadEnds.Analyze(network, Arcs, components);
            Peel(deadEnds);
            BuildStructure(components, deadEnds);
            (_prepared, _preparedVersion, _preparedDynamic) = (network, network.ClosureVersion, dynamicStep);
            if (Diagnostics.Enabled)
                Diagnostics.StructureBuilds++;
            Lap(ref Diagnostics.StructureTicks, started);
        }
    }

    /// <summary>
    /// Находит обратные клапаны, положение которых противоречит найденному решению, и давления тупиковых узлов, если
    /// они для этого нужны.
    /// </summary>
    /// <param name="options">
    /// Обратный расход в пределах <see cref="HydraulicOptions.FlowRateAccuracy"/> — погрешность баланса, а не поток;
    /// <see cref="CommitResults"/> записывает его нулём. Закрытый клапан открывает перепад больше
    /// <see cref="HydraulicOptions.PressureAccuracy"/>.
    /// </param>
    /// <returns>
    /// Индексы в <see cref="ComputationalNetwork.CheckValves"/>: открытые клапаны с обратным расходом, а если таких
    /// нет — закрытые с прямым перепадом. <see langword="null"/>, если все положения верны; тогда давления тупиковых
    /// узлов найдены.
    /// </returns>
    private List<int>? FindCheckValveViolators(HydraulicOptions options)
    {
        List<int>? violators = null;
        for (var i = 0; i < _checkValves.Length; i++)
            if (_checkValves[i] is var active and >= 0 && _inletFlows[active] < -options.FlowRateAccuracy)
                (violators ??= []).Add(i);

        // A dead end hanging on a rejected mode may have no pressure at all, so it is restored only when needed.
        violators ??= FindOpening(skipDeadEnds: true);
        if (violators is not null)
            return violators;
        var failure = RestoreDeadEnds(options);
        violators = FindOpening(skipDeadEnds: false);
        if (violators is null)
            failure?.Throw();
        return violators;

        List<int>? FindOpening(bool skipDeadEnds)
        {
            List<int>? opening = null;
            var valves = _network!.CheckValves;
            for (var i = 0; i < valves.Count; i++)
            {
                if (!valves[i].Arc.IsClosed)
                    continue;
                var branch = _network.Branches[valves[i].Branch];
                if (skipDeadEnds && (_isPeeled[branch.Start] || _isPeeled[branch.End]))
                    continue;
                if (NodesPressure[branch.Start] - NodesPressure[branch.End] > options.PressureAccuracy)
                    (opening ??= []).Add(i);
            }

            return opening;
        }
    }

    internal static void ValidateOptions(HydraulicOptions options)
    {
        Guard.IsNotNull(options);
        Guard.IsGreaterThan(options.MaxIterations, 0);
        Guard.IsTrue(double.IsFinite(options.PressureAccuracy) && options.PressureAccuracy > 0, nameof(options));
        Guard.IsTrue(double.IsFinite(options.FlowRateAccuracy) && options.FlowRateAccuracy > 0, nameof(options));
        Guard.IsTrue(double.IsFinite(options.RelativeAccuracy) && options.RelativeAccuracy >= 0, nameof(options));
    }

    /// <summary>Проверяет уравнения дуг, согласованность давлений и узловой баланс без поправок и записи в граф.</summary>
    /// <param name="graph">
    /// Расчётное состояние в Па и кг/с. Подача в сеть и расход от начала дуги к концу положительны.
    /// Для заданного расхода баланс проверяется по исходному <see cref="INodeModel.Flow"/>.
    /// </param>
    /// <param name="options">Абсолютные допуски невязок по давлению и массовому расходу.</param>
    /// <returns>
    /// Все невязки укладываются в соответствующие допуски. Неравные или неконечные массовые расходы
    /// на концах дуги дают <see langword="false"/>: невязка массового баланса считается бесконечной.
    /// </returns>
    /// <remarks>
    /// Один вызов <see cref="IHydraulicSolver.SolveHydraulic"/> на дугу с равными расходами на концах и
    /// O(N + M) операций для N узлов и M дуг помимо проверки составов на концах дуг.
    /// Обход не прерывается на первой дуге с неравными расходами, поэтому невязка давления учитывает все дуги.
    /// Закрытая дуга (<see cref="IClosableArc.IsClosed"/>) закона не вычисляет: любой ненулевой расход на её
    /// конце даёт <see langword="false"/>, давления концов сверяются с узлами.
    /// Труба <see cref="ISegmentedArc"/> проверяется по профилю: закон каждого сегмента, совпадение крайних
    /// точек с концами трубы и баланс во внутренних точках, O(S) для S сегментов. Расход концов должен
    /// совпадать с расходом первого сегмента. Многосегментная труба без профиля не проходит проверку.
    /// Метод проверяет только стационарное состояние: на графе после нестационарных шагов
    /// (<see cref="DynamicSolver.Step(double, HydraulicOptions?, CancellationToken)"/>) он возвращает <see langword="false"/>, так как расходы концов волновой
    /// трубы различаются, а профиль не стационарен.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Граф пуст, модель дуги не поддерживает ни <see cref="ISegmentedArc"/>, ни <see cref="IHydraulicSolver"/>,
    /// у дуги или узла нет модели, у узла неизвестный тип граничного условия, на концах дуги разные температуры или составы,
    /// состав не привязан к модели среды или несовместим с её каталогом.
    /// </exception>
    public bool CheckResiduals(Graph graph, HydraulicOptions options)
    {
        Guard.IsNotNull(graph);
        ValidateOptions(options);
        return HydraulicResiduals.Measure(graph).Within(options);
    }

    /// <summary>Начало замера стадии или 0, если диагностика выключена.</summary>
    private long Timestamp() => Diagnostics.Enabled ? Stopwatch.GetTimestamp() : 0;

    /// <summary>Добавляет к <paramref name="total"/> время с начала замера, если диагностика включена.</summary>
    private void Lap(ref long total, long started)
    {
        if (Diagnostics.Enabled)
            total += Stopwatch.GetTimestamp() - started;
    }

    /// <summary>Идентификатор узла графа или «#индекс (дуга id)» для дополнительного расчётного узла.</summary>
    private string NodeLabel(int index) => PressureComponents.NodeLabel(_network!, Arcs, index);

    private void CloneConditionsFromNetwork()
    {
        var network = _network!;
        for (var index = 0; index < NodesCount; index++)
        {
            // A temporary reference keeps its pressure of the accepted layer and its given flow.
            var pressure = network.Pressure(index);
            var row = _knownFlowRows[index];
            if (!network.IsPressureKnown(index))
            {
                var flow = network.ExternalFlow(index);
                if (!double.IsFinite(flow))
                    throw new ArgumentException($"У узла {NodeLabel(index)} задан неконечный расход.");

                if (row >= 0)
                    (NodePressureFromFlowRate[row], NodeFlowRateFromFlowRate[row]) = (pressure, flow);
            }

            if (!double.IsFinite(pressure) || pressure <= 0)
                throw new ArgumentException($"У узла {NodeLabel(index)} требуется положительное конечное давление.");

            NodesPressure[index] = pressure;
        }

        foreach (var (id, model) in network.ModelArcs)
            ValidateArcState(id, model.InletFlow, model.OutletFlow);

        for (var index = 0; index < ArcsCount; index++)
        {
            var branch = _activeIndices[index];
            var (inlet, outlet) = (network.BranchFlow(branch), network.BranchOutletFlow(branch));
            if (!double.IsFinite(inlet) || !double.IsFinite(outlet))
                throw new ArgumentException($"У дуги {Arcs[index].ArcId} задан неконечный начальный расход.");

            _inletFlows[index] = inlet;
            _outletFlows[index] = outlet;
        }
    }

    private static bool SameComposition(Flow inlet, Flow outlet)
    {
        if (ReferenceEquals(inlet.Mixture, outlet.Mixture))
            return true;

        return inlet.Mixture is { } first && outlet.Mixture is { } second &&
               SameFractions(first.Fractions, second.Fractions);
    }

    // Kept apart from SameComposition: the closure is allocated on entry, and most arcs share one mixture object.
    private static bool SameFractions(IReadOnlyDictionary<long, double> first, IReadOnlyDictionary<long, double> second) =>
        first.Count == second.Count &&
        first.All(pair => second.TryGetValue(pair.Key, out var fraction) && fraction == pair.Value);

    internal static void ValidateArcState(long arcId, Flow inlet, Flow outlet)
    {
        if (inlet.Temperature != outlet.Temperature || !SameComposition(inlet, outlet))
            throw new ArgumentException($"У дуги {arcId} разные температуры или составы на концах.");

        // Линейным моделям без данных среды каталог не нужен.
        if (inlet.Mixture is null && outlet.Mixture is null)
            return;

        if (inlet.Mixture is null || outlet.Mixture is null ||
            inlet.PropertiesModel is not { } model || outlet.PropertiesModel is not { } outletModel)
            throw new ArgumentException($"У дуги {arcId} требуется привязка обоих составов к модели среды.");

        try
        {
            // Равенство долей по Id ещё не гарантирует совпадения паспортов партий.
            model.Validate(inlet.Mixture);
            if (!ReferenceEquals(inlet.Mixture, outlet.Mixture))
                model.Validate(outlet.Mixture);
            if (!ReferenceEquals(model, outletModel))
                outletModel.Validate(outlet.Mixture);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"У дуги {arcId} состав несовместим с каталогом. {error.Message}", error);
        }
    }

    /// <summary>Выполняет итерации МГГ от текущего приближения.</summary>
    /// <param name="options">Допуски и предел итераций.</param>
    /// <param name="token">Токен отмены.</param>
    /// <param name="repeated">
    /// Повтор после переключения клапанов: приближение взято из принятого слоя, а двухполюсники хранят концевые
    /// расходы отвергнутого прохода, поэтому нулевая невязка ещё не означает согласованных расходов и нужна
    /// хотя бы одна поправка.
    /// </param>
    private void SolveHydraulic(HydraulicOptions options, CancellationToken token, bool repeated)
    {
        var smallStep = false;
        var (inletCorrection, outletCorrection) = (_inletCorrection, _outletCorrection);
        for (var iteration = 0; ; iteration++)
        {
            token.ThrowIfCancellationRequested();

            var started = Timestamp();
            EvaluateBranches();
            var flowRateBalance = GetFlowRateBalance();
            var balanced = ResidualsWithinTolerance(options, flowRateBalance);
            var converged = balanced &&
                            (smallStep || ((!repeated || iteration > 0) && ResidualsAreZero() && Array.TrueForAll(flowRateBalance, r => r == 0)));
            Lap(ref Diagnostics.EvaluateTicks, started);
            if (converged)
                return;

            if (iteration == options.MaxIterations && !balanced)
                break;

            if (Diagnostics.Enabled)
                Diagnostics.Iterations++;
            started = Timestamp();
            LinearizeLaws(options);
            Lap(ref Diagnostics.LinearizeTicks, started);
            var pressureCorrection = SolveNodalSystem();

            started = Timestamp();
            GetFlowCorrections(pressureCorrection, inletCorrection, outletCorrection);
            smallStep = CorrectionsWithinTolerance(pressureCorrection, NodePressureFromFlowRate,
                            options.PressureAccuracy, options.RelativeAccuracy) &&
                        CorrectionsWithinTolerance(inletCorrection, _inletFlows,
                            options.FlowRateAccuracy, options.RelativeAccuracy) &&
                        CorrectionsWithinTolerance(outletCorrection, _outletFlows,
                            options.FlowRateAccuracy, options.RelativeAccuracy);

            // На пределе разрешаем проверить следующую поправку без изменения состояния.
            if (iteration == options.MaxIterations)
            {
                Lap(ref Diagnostics.CorrectTicks, started);
                if (smallStep)
                    return;
                break;
            }

            CorrectPressures(pressureCorrection);
            CorrectFlowRates(pressureCorrection, inletCorrection, outletCorrection);
            Lap(ref Diagnostics.CorrectTicks, started);
        }

        throw new InvalidOperationException($"МГГ не достиг заданной точности. Лимит итераций: {options.MaxIterations}.");
    }

    /// <summary>
    /// Вычисляет законы арок <see cref="LawBranch"/> и линеаризации элементов <see cref="TwoPortBranch"/> в
    /// текущем состоянии.
    /// </summary>
    private void EvaluateBranches()
    {
        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            var (start, end) = (NodesPressure[arc.Start], NodesPressure[arc.End]);
            if (arc is TwoPortBranch port)
            {
                var linearization = port.Element.Linearize(start, end);
                if (!linearization.IsFinite)
                    throw new InvalidOperationException($"У дуги {arc.ArcId} неконечная невязка или производная.");
                _ports[index] = linearization;
                continue;
            }

            var parameters = ((LawBranch)arc).Solve(start, end, _inletFlows[index]);
            if (!double.IsFinite(parameters.Factor) ||
                !double.IsFinite(parameters.InletPressureDerivative) ||
                !double.IsFinite(parameters.OutletPressureDerivative) ||
                !double.IsFinite(parameters.FlowRateDerivative))
            {
                throw new InvalidOperationException($"У дуги {arc.ArcId} неконечная невязка или производная.");
            }

            _laws[index] = parameters;
        }
    }

    /// <summary>
    /// Переводит законы арок <see cref="LawBranch"/> в линеаризации концевых расходов:
    /// ĝ = G − F/F_G, Y_нач = −F_нач/F_G, Y_кон = −F_кон/F_G для обоих концов.
    /// </summary>
    /// <remarks>
    /// Дуга между заданными давлениями с нулевой невязкой поправки не получает. Затраты O(M) на итерацию.
    /// </remarks>
    private void LinearizeLaws(HydraulicOptions options)
    {
        for (var index = 0; index < ArcsCount; index++)
            if (Arcs[index] is LawBranch arc)
                _ports[index] = LinearizeLaw(_inletFlows[index], _laws[index],
                    InverseFlowDerivative(index, arc, _laws[index], options));
    }

    /// <summary>Адаптер закона дуги: ĝ = G − F/F_G и Y = −[F_нач, F_кон]/F_G для обоих концов.</summary>
    /// <param name="flow">Текущий расход дуги G, кг/с.</param>
    /// <param name="law">Невязка и производные закона в текущем состоянии.</param>
    /// <param name="inverseDerivative">Обратная производная 1/F_G, кг/(с·Па), или ноль, если поправка не нужна.</param>
    internal static PortLinearization LinearizeLaw(double flow, ArcParameters law, double inverseDerivative)
    {
        var predicted = flow - inverseDerivative * law.Factor;
        var byStart = -inverseDerivative * law.InletPressureDerivative;
        var byEnd = -inverseDerivative * law.OutletPressureDerivative;
        return new PortLinearization(predicted, predicted, byStart, byEnd, byStart, byEnd, Math.Abs(law.Factor));
    }

    /// <summary>Узловая система последней построенной структуры (<see cref="BuildStructure"/>); для тестов.</summary>
    internal NodalSystem? System => _system;

    /// <summary>Число независимых блоков линейного решателя последней построенной структуры; для тестов.</summary>
    internal int BlockCount => _linearSolver?.BlockCount ?? 0;

    /// <summary>Предел потоков линейного решателя в последнем расчёте, 0 — автоматически; для тестов.</summary>
    internal int LinearSolverDegree => _linearSolver?.MaxDegreeOfParallelism ?? 0;

    private double InverseFlowDerivative(int index, LawBranch arc, ArcParameters law, HydraulicOptions options)
    {
        var fixedPressures = _knownFlowRows[arc.Start] < 0 && _knownFlowRows[arc.End] < 0;
        var residual = Math.Abs(law.Factor);
        var slope = law.FlowRateDerivative;
        if (fixedPressures && residual == 0)
            return 0;

        // Between fixed pressures a residual at the roundoff of the pressures needs no correction: an arc at rest keeps
        // an exact zero flow instead of rounding noise, and its law may even be flat there.
        if (fixedPressures && _inletFlows[index] == 0)
        {
            var pressure = Math.Max(NodesPressure[arc.Start], NodesPressure[arc.End]);
            var roundoff = Math.Max(double.Epsilon, Math.ScaleB(pressure, -53));
            if (residual <= Math.Min(options.PressureAccuracy, roundoff))
                return 0;
        }

        var inverseDerivative = 1.0 / slope;
        if (!double.IsFinite(inverseDerivative) || inverseDerivative == 0)
            throw new InvalidOperationException($"У дуги {arc.ArcId} нельзя обратить производную по расходу.");

        return inverseDerivative;
    }

    /// <summary>Собирает узловую систему J·δp = −r по линеаризациям арок и решает её.</summary>
    /// <returns>Поправки свободных давлений в рабочем массиве решателя, действительные до следующей итерации.</returns>
    private double[] SolveNodalSystem()
    {
        if (NodesWithKnownFlowCount == 0)
            return _pressureCorrection;

        var started = Timestamp();
        var system = _system!;
        system.Reset(NodeFlowRateFromFlowRate);
        for (var index = 0; index < ArcsCount; index++)
            system.Stamp(index, _ports[index]);

        var rightSide = _rightSide;
        var residual = system.Residual;
        for (var row = 0; row < system.RowCount; row++)
            rightSide[row] = -residual[row];
        Lap(ref Diagnostics.AssembleTicks, started);

        if (Diagnostics.Enabled)
            Diagnostics.LinearSolves++;
        started = Timestamp();
        _linearSolver!.Solve(system.Values, rightSide, _pressureCorrection, system.Magnitudes);
        // The first solve touches the new arrays of the blocks, so it belongs to the structure stage.
        if (_firstSolvePending)
            Lap(ref Diagnostics.StructureTicks, started);
        else
            Lap(ref Diagnostics.LuTicks, started);
        _firstSolvePending = false;
        return _pressureCorrection;
    }

    private double EndCorrection(double[] pressureCorrection, int node)
    {
        var row = _knownFlowRows[node];
        return row < 0 ? 0 : pressureCorrection[row];
    }

    /// <summary>Поправки концевых расходов: новый расход ĝ + Y·δp минус текущий.</summary>
    private void GetFlowCorrections(double[] pressureCorrection, double[] inletCorrection, double[] outletCorrection)
    {
        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            var l = _ports[index];
            var (start, end) = (EndCorrection(pressureCorrection, arc.Start), EndCorrection(pressureCorrection, arc.End));
            inletCorrection[index] = l.InletFlow + l.InletByInlet * start + l.InletByOutlet * end - _inletFlows[index];
            outletCorrection[index] = l.OutletFlow + l.OutletByInlet * start + l.OutletByOutlet * end - _outletFlows[index];
        }
    }

    // Как в FlowOrientation, складываем знаковые вклады в порядке дуг, затем внешнюю подачу.
    internal static void AddArcFlow(CompensatedSum[] sums, Dictionary<Node, int> rows, Arc arc, double rate)
    {
        if (arc.Start == arc.End)
            return;
        sums[rows[arc.Start]].Add(-rate);
        sums[rows[arc.End]].Add(rate);
    }

    /// <returns>Суммы в рабочем массиве решателя, действительные до следующего вызова.</returns>
    private CompensatedSum[] SumArcFlows()
    {
        var sums = _sums;
        Array.Clear(sums);
        for (int i = 0; i < ArcsCount; i++)
        {
            var arc = Arcs[i];
            var (inlet, outlet) = (_inletFlows[i], _outletFlows[i]);
            if (arc.Start == arc.End)
            {
                // A loop of one law carries the same flow in and out; a two-port loop may store mass.
                if (inlet != outlet)
                    sums[arc.Start].Add(outlet - inlet);
                continue;
            }

            sums[arc.Start].Add(-inlet);
            sums[arc.End].Add(outlet);
        }

        return sums;
    }

    /// <returns>
    /// Небаланс строк МГГ, затем временных опор, в рабочем массиве решателя, действительный до следующей итерации.
    /// </returns>
    private double[] GetFlowRateBalance()
    {
        var sums = SumArcFlows();
        var balance = _balance;
        for (int row = 0; row < NodesWithKnownFlowCount; row++)
        {
            var sum = sums[NodesWithKnownFlow[row]];
            sum.Add(NodeFlowRateFromFlowRate[row]);
            balance[row] = sum.Value;
        }

        // The excluded balance of a temporary reference closes only through its given flow.
        for (var k = 0; k < _references.Length; k++)
        {
            var node = _references[k];
            var sum = sums[node];
            sum.Add(_network!.ExternalFlow(node));
            balance[NodesWithKnownFlowCount + k] = sum.Value;
        }
        return balance;
    }

    // Newton iterates may pass through non-positive pressures on the way from a poor initial flow; only the solution
    // has to be physical.
    private void RequirePositivePressures()
    {
        foreach (var node in NodesWithKnownFlow)
            if (NodesPressure[node] <= 0)
                throw new InvalidOperationException($"Решение даёт недопустимое давление в узле {NodeLabel(node)}.");

        foreach (var arc in Arcs)
            if (arc is TwoPortBranch { Element: SegmentedTwoPort pipe } && pipe.LowestPressure() <= 0)
                throw new InvalidOperationException($"Решение даёт недопустимое давление внутри дуги {arc.ArcId}.");
    }

    private void CorrectPressures(double[] pressureCorrection)
    {
        for (var row = 0; row < NodesWithKnownFlowCount; row++)
        {
            var node = NodesWithKnownFlow[row];
            var pressure = NodePressureFromFlowRate[row] += pressureCorrection[row];
            if (!double.IsFinite(pressure))
                throw new InvalidOperationException($"Поправка дала недопустимое давление в узле {NodeLabel(node)}.");

            NodesPressure[node] = pressure;
        }
    }

    /// <summary>Применяет поправки концевых расходов и передаёт поправки давлений концов элементам.</summary>
    private void CorrectFlowRates(double[] pressureCorrection, double[] inletCorrection, double[] outletCorrection)
    {
        for (var index = 0; index < ArcsCount; index++)
        {
            var l = _ports[index];
            var arc = Arcs[index];
            var (start, end) = (EndCorrection(pressureCorrection, arc.Start), EndCorrection(pressureCorrection, arc.End));
            // The new flows are computed as ĝ + Y·δp, so that both ends of an arc with one law stay bitwise equal.
            _inletFlows[index] = l.InletFlow + l.InletByInlet * start + l.InletByOutlet * end;
            _outletFlows[index] = l.OutletFlow + l.OutletByInlet * start + l.OutletByOutlet * end;
            if (!double.IsFinite(_inletFlows[index]) || !double.IsFinite(_outletFlows[index]))
                throw new InvalidOperationException("Поправка дала неконечный расход.");
        }

        for (var index = 0; index < ArcsCount; index++)
            if (Arcs[index] is TwoPortBranch port)
                port.Element.Correct(EndCorrection(pressureCorrection, port.Start),
                    EndCorrection(pressureCorrection, port.End));
    }

    private bool ResidualsWithinTolerance(HydraulicOptions options, double[] flowRateBalance)
    {
        for (var index = 0; index < ArcsCount; index++)
            if (Residual(index) > options.PressureAccuracy || MassResidual(index) > options.FlowRateAccuracy)
                return false;

        foreach (var balance in flowRateBalance)
            if (Math.Abs(balance) > options.FlowRateAccuracy)
                return false;

        return true;
    }

    private bool ResidualsAreZero()
    {
        for (var index = 0; index < ArcsCount; index++)
            if (Residual(index) != 0 || MassResidual(index) != 0)
                return false;

        return true;
    }

    /// <summary>Небаланс массы внутри элемента, кг/с; у арок с законом ноль.</summary>
    private double MassResidual(int index) =>
        Arcs[index] is TwoPortBranch ? _ports[index].LocalMassResidual : 0;

    /// <summary>Невязка арки, Па: |F| закона или собственная невязка элемента.</summary>
    private double Residual(int index) =>
        Arcs[index] is TwoPortBranch ? _ports[index].LocalResidual : Math.Abs(_laws[index].Factor);

    private static bool CorrectionsWithinTolerance(double[] corrections, double[] values,
        double absolute, double relative)
    {
        for (var i = 0; i < corrections.Length; i++)
            if (!double.IsFinite(corrections[i]) || Math.Abs(corrections[i]) > absolute + relative * Math.Abs(values[i]))
                return false;

        return true;
    }

    /// <summary>Вычисляет реакции узлов с заданным давлением по расходам всех арок.</summary>
    /// <returns>Внешний расход по индексу расчётного узла, кг/с; для узлов с заданным расходом не используется.</returns>
    private double[] GetReactions()
    {
        var sums = SumArcFlows();
        var reactions = _reactions;
        for (var index = 0; index < NodesCount; index++)
        {
            if (!_network!.IsPressureKnown(index))
                continue;
            var flow = -sums[index].Value;
            if (!double.IsFinite(flow))
                throw new InvalidOperationException("Расчёт дал неконечный внешний расход.");
            reactions[index] = flow;
        }

        return reactions;
    }

    /// <summary>Сохраняет давления, реакции и расходы арок в расчётном представлении.</summary>
    /// <remarks>
    /// Для заданного расхода, в том числе у временной опоры, невязка проверена отдельно, само задание не округляем
    /// до −BG.
    /// Закрытые арки получают точный ноль на обоих концах, даже если итераций не потребовалось.
    /// </remarks>
    private void CommitResults(double[] reactions)
    {
        var network = _network!;
        for (var index = 0; index < NodesCount; index++)
        {
            network.SetPressure(index, NodesPressure[index]);
            if (network.IsPressureKnown(index))
                network.SetExternalFlow(index, reactions[index]);
        }

        for (var index = 0; index < ArcsCount; index++)
            network.SetBranchFlows(_activeIndices[index], _inletFlows[index], _outletFlows[index]);
        foreach (var index in _checkValves)
            if (index >= 0 && _inletFlows[index] < 0)
                network.SetBranchFlows(_activeIndices[index], 0, 0);
        foreach (var (_, index, _) in _peeled)
            network.SetBranchFlows(index, 0, 0);
        foreach (var index in _closedIndices)
            network.SetBranchFlows(index, 0, 0);
    }

    /// <summary>
    /// Строит структуру расчётного представления без анализа компонент: все узлы со свободным давлением — строки
    /// МГГ, временных опор нет; для тестов узловой системы.
    /// </summary>
    /// <param name="network">Расчётное представление графа.</param>
    /// <remarks>
    /// Активные арки выбираются по текущему режиму закрытия. Время и дополнительная память пропорциональны числу
    /// расчётных узлов и арок. Следующий <see cref="Solve(ComputationalNetwork, HydraulicOptions, CancellationToken, bool, bool, int)"/>
    /// строит структуру заново.
    /// </remarks>
    internal void Initialize(ComputationalNetwork network)
    {
        Guard.IsNotNull(network);
        // Any direct call replaces the prepared structure: a later Solve of the previous network must rebuild it.
        _prepared = null;
        BindNodes(network);
        SelectBranches(network);
        _peeled = [];
        BuildStructure(null, null);
    }

    /// <summary>Запоминает расчётное представление и создаёт рабочие векторы по всем его узлам.</summary>
    /// <param name="network">Расчётное представление графа.</param>
    /// <remarks>Затраты O(N) для N расчётных узлов; при смене режима того же представления не повторяются.</remarks>
    private void BindNodes(ComputationalNetwork network)
    {
        _network = network;
        NodesCount = network.NodeCount;
        NodesPressure = new double[NodesCount];
        _sums = new CompensatedSum[NodesCount];
        _reactions = new double[NodesCount];
    }

    /// <summary>
    /// Нумерует строки свободных давлений с учётом временных опор и строит шаблон узловой матрицы, разбиение на
    /// блоки и рабочие массивы по активным аркам <see cref="Arcs"/>.
    /// </summary>
    /// <param name="components">
    /// Опоры компонент или <see langword="null"/>, если временных опор нет (<see cref="Initialize"/>).
    /// </param>
    /// <param name="deadEnds">
    /// Тупиковые ветви, уже исключённые из <see cref="Arcs"/> (<see cref="Peel"/>), или <see langword="null"/>, если
    /// их нет (<see cref="Initialize"/>).
    /// </param>
    /// <remarks>
    /// Закрытые и отсечённые арки не входят в шаблон, отсечённые узлы не получают строк. Затраты O(N + M log M), как
    /// у построения <see cref="NodalSystem"/>, плюс анализ блоков в конструкторе <see cref="SparseBlockSolver"/>.
    /// </remarks>
    private void BuildStructure(PressureComponents? components, DeadEnds? deadEnds)
    {
        var network = _network!;
        var peeled = new bool[NodesCount];
        foreach (var node in deadEnds?.Nodes ?? [])
            peeled[node] = true;
        var nodesWithKnownFlow = new List<int>();
        var knownFlowRows = new int[NodesCount];
        for (var index = 0; index < NodesCount; index++)
        {
            var free = !network.IsPressureKnown(index) && components?.IsReference(index) != true && !peeled[index];
            knownFlowRows[index] = free ? nodesWithKnownFlow.Count : -1;
            if (free)
                nodesWithKnownFlow.Add(index);
        }

        _components = components;
        _deadEnds = deadEnds;
        _isPeeled = peeled;
        _checkValves = [.. network.CheckValves.Select(valve => Math.Max(-1, Array.BinarySearch(_activeIndices, valve.Branch)))];
        _references = components?.References ?? [];
        NodesWithKnownFlow = [.. nodesWithKnownFlow];
        _knownFlowRows = knownFlowRows;
        NodePressureFromFlowRate = new double[NodesWithKnownFlowCount];
        NodeFlowRateFromFlowRate = new double[NodesWithKnownFlowCount];
        _balance = new double[NodesWithKnownFlowCount + _references.Length];
        _rightSide = new double[NodesWithKnownFlowCount];
        _pressureCorrection = new double[NodesWithKnownFlowCount];

        _inletCorrection = new double[ArcsCount];
        _outletCorrection = new double[ArcsCount];
        _system = new NodalSystem(_knownFlowRows, NodesWithKnownFlowCount, Arcs);
        _linearSolver = new SparseBlockSolver(_system.RowCount, _system.RowPointers, _system.Columns);
        _firstSolvePending = true;
        Diagnostics.BlockCount = _linearSolver.BlockCount;
        Diagnostics.LargestBlock = _linearSolver.LargestBlock;
        Diagnostics.NonZeros = _system.Columns.Length;
        Diagnostics.PeeledNodes = _peeled.Length;
        _inletFlows = new double[ArcsCount];
        _outletFlows = new double[ArcsCount];
        _laws = new ArcParameters[ArcsCount];
        _ports = new PortLinearization[ArcsCount];
    }

    /// <summary>
    /// Выбирает активные арки в исходном порядке и запоминает индексы активных и закрытых арок представления.
    /// </summary>
    /// <param name="network">Расчётное представление графа.</param>
    /// <remarks>Режим закрытия читается из маски <see cref="ComputationalNetwork.IsClosed"/>. Затраты O(M).</remarks>
    private void SelectBranches(ComputationalNetwork network)
    {
        var branches = network.Branches;
        var closed = 0;
        for (var index = 0; index < branches.Count; index++)
            if (network.IsClosed(index))
                closed++;

        var arcs = new Branch[branches.Count - closed];
        var activeIndices = new int[arcs.Length];
        var closedIndices = new int[closed];
        var (active, shut) = (0, 0);
        for (var index = 0; index < branches.Count; index++)
        {
            var branch = branches[index];
            if (network.IsClosed(index))
            {
                closedIndices[shut++] = index;
                continue;
            }

            arcs[active] = branch;
            activeIndices[active++] = index;
        }

        Arcs = arcs;
        _activeIndices = activeIndices;
        _closedIndices = closedIndices;
    }

    /// <summary>
    /// Исключает арки тупиковых ветвей из <see cref="Arcs"/> и запоминает их в порядке отсечения для
    /// <see cref="RestoreDeadEnds"/>.
    /// </summary>
    /// <param name="deadEnds">Тупиковые ветви по текущим <see cref="Arcs"/>.</param>
    /// <remarks>Затраты O(M).</remarks>
    private void Peel(DeadEnds deadEnds)
    {
        var peeled = new (Branch Arc, int Index, int Node)[deadEnds.Nodes.Length];
        var removed = new bool[ArcsCount];
        for (var k = 0; k < peeled.Length; k++)
        {
            var arc = deadEnds.Arcs[k];
            removed[arc] = true;
            peeled[k] = (Arcs[arc], _activeIndices[arc], deadEnds.Nodes[k]);
        }

        if (peeled.Length > 0)
        {
            var arcs = new Branch[ArcsCount - peeled.Length];
            var activeIndices = new int[arcs.Length];
            var kept = 0;
            for (var index = 0; index < ArcsCount; index++)
            {
                if (removed[index])
                    continue;
                arcs[kept] = Arcs[index];
                activeIndices[kept++] = _activeIndices[index];
            }

            Arcs = arcs;
            _activeIndices = activeIndices;
        }

        _peeled = peeled;
    }

    /// <summary>
    /// Находит давления отсечённых узлов после сходимости МГГ: от корня каждой тупиковой ветви к листьям закон
    /// отсечённой арки решается при нулевом расходе относительно давления отсечённого конца.
    /// </summary>
    /// <param name="options">Точность скалярного метода Ньютона (<see cref="DeadEnds.SolvePressure{TLaw}"/>).</param>
    /// <remarks>
    /// Обратный порядок отсечения гарантирует, что давление другого конца уже известно. Расходы отсечённых арок —
    /// точный ноль. Арка <see cref="ModelBranch"/> пишет состояние модели при найденном давлении, стационарная
    /// труба — нулевой профиль. Затраты O(P) вычислений законов на итерацию для P отсечённых арок.
    /// </remarks>
    /// <returns>
    /// Первый отказ или <see langword="null"/>. Ненайденное давление и все давления за ним — NaN, остальные ветви
    /// восстановлены: в отвергаемом режиме клапанов часть тупиков может не иметь решения.
    /// </returns>
    private ExceptionDispatchInfo? RestoreDeadEnds(HydraulicOptions options)
    {
        ExceptionDispatchInfo? failure = null;
        for (var k = _peeled.Length - 1; k >= 0; k--)
        {
            var (arc, _, node) = _peeled[k];
            var atEnd = arc.End == node;
            var known = NodesPressure[atEnd ? arc.Start : arc.End];
            NodesPressure[node] = double.NaN;
            if (double.IsNaN(known))
                continue;
            try
            {
                NodesPressure[node] = arc switch
                {
                    LawBranch law => DeadEnds.SolvePressure(new BranchAtZeroFlow(law), known, atEnd, options, arc.ArcId),
                    TwoPortBranch { Element: SegmentedTwoPort pipe } => pipe.SolveZeroFlow(known, atEnd, options),
                    _ => throw new UnreachableException()
                };
            }
            catch (InvalidOperationException error)
            {
                failure ??= ExceptionDispatchInfo.Capture(error);
            }
        }

        return failure;
    }

    internal static Dictionary<Node, int> IndexNodes(IReadOnlyList<Node> nodes)
    {
        var rows = new Dictionary<Node, int>(nodes.Count);
        for (var row = 0; row < nodes.Count; row++)
            rows.Add(nodes[row], row);

        return rows;
    }
}
