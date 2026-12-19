using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Network;
using HydroNet.Solvers.Network;

namespace HydroNet.Solvers;

/// <summary>
/// Владеет временем и принятым состоянием нестационарного расчёта сети и выполняет атомарный шаг по времени.
/// </summary>
/// <remarks>
/// Для описания трубы <see cref="IPipeArc"/> решатель создаёт в <see cref="Initialize"/> расчётную трубу
/// (<see cref="IPipeArc.CreateCalculation"/> с <see cref="CalculationKind.Wave"/>). Волновая расчётная труба
/// (<see cref="IWaveArc"/>) на шаге считается методом
/// характеристик и видна узловому решателю как двухполюсник с развязанными концами: G_вх = (p_вх − C⁻₀)/R_вх,
/// G_вых = (C⁺_N − p_вых)/R_вых (<see cref="WaveClosures"/>). Другие элементы <see cref="ITwoPortArc"/> входят в систему своей
/// линеаризацией концов. Стационарная расчётная труба <see cref="ISegmentedArc"/> решается своими сегментами,
/// остальные дуги — своим стационарным законом. Расчётное
/// представление строится один раз в <see cref="Initialize"/>; между шагами можно менять заданные значения
/// узлов, сопротивление клапана и частоту насоса, но не тип границы и не топологию. Состав и температура не
/// пересчитываются. Давления абсолютные, Па; массовый расход, кг/с, положителен от начала дуги к концу.
/// Один экземпляр предназначен для последовательных вызовов.
/// <para>
/// Стационарный расчёт графа после <see cref="Initialize"/> (<see cref="StaticSolver.Solve"/> или
/// <see cref="HydraulicSolver.Solve(Graph, HydraulicOptions?, CancellationToken)"/>) записывает описанию трубы новый
/// стационарный профиль, и волновая расчётная труба этого решателя перестаёт быть источником профиля и
/// замороженной: это новое начальное состояние, и <see cref="Step"/> и <see cref="GetMaxTimeStep"/> бросают
/// <see cref="InvalidOperationException"/> до повторного <see cref="Initialize"/>. Известное ограничение: если
/// <see cref="StaticSolver"/> завершился ошибкой после того, как гидравлический проход уже записал профиль,
/// описание остаётся с новым стационарным профилем (расходы графа восстанавливаются), поэтому
/// <see cref="Initialize"/> нужно вызвать заново.
/// </para>
/// </remarks>
public sealed class DynamicSolver
{
    private readonly HydraulicSolver _hydraulic;
    private Graph? _graph;
    private ComputationalNetwork? _network;
    private WaveTwoPort[] _waves = [];
    private ITwoPortArc[] _ports = [];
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
    /// Замораживает свойства волновых дуг по их стационарным профилям и строит расчётное представление шага.
    /// </summary>
    /// <param name="graph">
    /// Граф после успешного стационарного расчёта (<see cref="StaticSolver.Solve"/> или
    /// <see cref="HydraulicSolver.Solve(Graph, HydraulicOptions?, CancellationToken)"/>): модели у всех узлов и
    /// дуг, стационарный профиль у каждой волновой дуги.
    /// </param>
    /// <param name="time">Начальное время, с.</param>
    /// <remarks>
    /// Запоминает число узлов и дуг графа: <see cref="Step"/> после их изменения отклоняется до повторной
    /// инициализации. Повторный вызов замораживает свойства заново по текущему принятому слою. При исключении
    /// решатель остаётся неинициализированным; волновые дуги, замороженные до ошибки, остаются замороженными.
    /// Затраты O(N + M + S) и O(S) вычислений свойств среды для S сегментов.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Граф пуст, время неконечно, у узла или дуги нет модели, тип граничного условия неизвестен или модель
    /// дуги не поддерживает ни <see cref="ISegmentedArc"/>, ни <see cref="IHydraulicSolver"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// У волновой дуги нет стационарного профиля, состава или допустимой волновой модели.
    /// </exception>
    public void Initialize(Graph graph, double time = 0)
    {
        Guard.IsNotNull(graph);
        Guard.IsTrue(double.IsFinite(time), nameof(time));
        Guard.IsGreaterThan(graph.Nodes.Count, 0, nameof(graph));
        Reset();

        var network = ComputationalNetwork.Create(graph);
        var waves = new List<WaveTwoPort>();
        var ports = new List<ITwoPortArc>();
        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            var start = network.GraphNodeIndex(arc.Start);
            var end = network.GraphNodeIndex(arc.End);
            var calculation = PipeCalculations.For(model, CalculationKind.Wave);
            ITwoPortArc? port = null;
            if (calculation is IWaveArc { IsWave: true } wave)
            {
                if (model is IPipeArc { HasProfile: false } or ISegmentedArc { HasProfile: false })
                    throw new InvalidOperationException($"У волновой дуги {arc.Id} нет стационарного профиля.");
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

        // The network is complete and valid before any pipe changes state.
        foreach (var wave in waves)
            wave.Wave.FreezeProperties();

        _graph = graph;
        _network = network;
        _waves = [.. waves];
        _ports = [.. ports];
        _nodeCount = graph.Nodes.Count;
        _arcCount = graph.Arcs.Count;
        Time = time;
    }

    /// <summary>Возвращает наибольший шаг по времени, допустимый условием Куранта для принятого состояния, с.</summary>
    /// <returns>Минимум <see cref="IWaveArc.GetMaxTimeStep"/> по волновым дугам или +∞, если их нет.</returns>
    /// <remarks>Затраты O(S) по сегментам волновых дуг.</remarks>
    /// <exception cref="InvalidOperationException">
    /// Решатель не инициализирован, граф изменился или после <see cref="Initialize"/> над ним выполнен
    /// стационарный расчёт, записавший описаниям труб новый профиль: нужен повторный <see cref="Initialize"/>.
    /// </exception>
    public double GetMaxTimeStep()
    {
        RequireInitialized();
        var limit = double.PositiveInfinity;
        foreach (var wave in _waves)
            limit = Math.Min(limit, wave.Wave.GetMaxTimeStep());
        return limit;
    }

    /// <summary>Продвигает принятое состояние на один шаг по времени.</summary>
    /// <param name="timeStep">Шаг Δt, с: положительный, конечный и не больше <see cref="GetMaxTimeStep"/>.</param>
    /// <param name="options">Допуски МГГ. Если не заданы, используются <see cref="HydraulicOptions"/> по умолчанию.</param>
    /// <param name="token">Токен отмены шага.</param>
    /// <remarks>
    /// Порядок: проверка шага и перечитывание границ узлов; <see cref="ITwoPortArc.BeginStep"/> всех
    /// двухполюсников (у волновых дуг — <see cref="IWaveArc.PrepareStep"/>); МГГ по представлению шага;
    /// <see cref="ITwoPortArc.CompleteStep"/>, запись узлов графа и остальных дуг и <see cref="Time"/> += Δt.
    /// Исключение узлового решателя оставляет время, давления, расходы и профили принятого слоя прежними: он сам
    /// восстанавливает граф, а принятые слои двухполюсников меняются только в <see cref="ITwoPortArc.CompleteStep"/>. После успешного МГГ исключений нет:
    /// допустимость значений на концах волновых дуг гарантирует узловой решатель. Затраты — подготовка
    /// O(S) и итерации МГГ, каждая с LU-разложением узловой матрицы.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Шаг неконечен, неположителен или превышает допустимый.</exception>
    /// <exception cref="ArgumentException">Недопустимые допуски или граничные значения, отклонённые МГГ.</exception>
    /// <exception cref="InvalidOperationException">
    /// Решатель не инициализирован, граф изменил число узлов или дуг, у узла сменился тип границы, новый слой
    /// волновой дуги недопустим, МГГ не сошёлся или дал неконечные невязки. Также решатель считается
    /// неинициализированным после стационарного расчёта того же графа (см. примечания к классу).
    /// </exception>
    /// <exception cref="OperationCanceledException">Шаг отменён через <paramref name="token"/>.</exception>
    public void Step(double timeStep, HydraulicOptions? options = null, CancellationToken token = default)
    {
        RequireInitialized();
        var network = _network!;
        if (!double.IsFinite(timeStep) || timeStep <= 0 || timeStep > GetMaxTimeStep())
            throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                "Шаг по времени должен быть положительным, конечным и не больше допустимого по условию Куранта.");
        options ??= new HydraulicOptions();
        HydraulicSolver.ValidateOptions(options);
        token.ThrowIfCancellationRequested();
        network.RefreshBoundaries();

        foreach (var port in _ports)
            port.BeginStep(timeStep);

        _hydraulic.Solve(network, options, token);

        // No end-value validation here: the nodal solver has already committed into the graph, so a throw would
        // leave partial state. It guarantees what CompleteStep requires: pressures of graph nodes (known or free)
        // are finite and positive (CheckPressureBoundaries / CorrectPressures), flows are finite (CorrectFlowRates).
        foreach (var port in _ports)
            port.CompleteStep();

        network.WriteResults();
        Time += timeStep;
    }

    private void Reset()
    {
        _graph = null;
        _network = null;
        _waves = [];
        _ports = [];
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
