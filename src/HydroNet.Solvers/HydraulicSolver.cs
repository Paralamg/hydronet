using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Network;
using HydroNet.Numerics;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;

namespace HydroNet.Solvers;

/// <summary>Решает стационарную гидравлическую задачу методом глобального градиента.</summary>
public sealed class HydraulicSolver
{
    private Dictionary<Node, int> _nodeRows = new();
    private Dictionary<Node, int> _knownFlowRows = new();

    /// <summary>Узлы в порядке добавления в <see cref="Graph"/>.</summary>
    private IReadOnlyList<Node> Nodes { get; set; } = [];

    /// <summary>Дуги в порядке добавления в <see cref="Graph"/>.</summary>
    private IReadOnlyList<Arc> Arcs { get; set; } = [];

    /// <summary>Узлы с заданным расходом в порядке следования в <see cref="Nodes"/>.</summary>
    private IReadOnlyList<Node> NodesWithKnownFlow { get; set; } = [];

    /// <summary>Число узлов.</summary>
    private int NodesCount => Nodes.Count;

    /// <summary>Число дуг.</summary>
    private int ArcsCount => Arcs.Count;

    /// <summary>Число узлов с заданным расходом.</summary>
    private int NodesWithKnownFlowCount => NodesWithKnownFlow.Count;

    /// <summary>Вектор абсолютных давлений в Па в порядке <see cref="Nodes"/>.</summary>
    private Vector<double> NodesPressure { get; set; } = new DenseVector(0);

    /// <summary>Вектор абсолютных давлений в Па в порядке <see cref="NodesWithKnownFlow"/>.</summary>
    private Vector<double> NodePressureFromFlowRate { get; set; } = new DenseVector(0);

    /// <summary>Вектор заданных массовых расходов в кг/с в порядке <see cref="NodesWithKnownFlow"/>. Подача в сеть положительна.</summary>
    private Vector<double> NodeFlowRateFromFlowRate { get; set; } = new DenseVector(0);

    private Matrix<double> _incidenceMatrixFromFlowRate = new SparseMatrix(0, 0);
    private Matrix<double> _incidenceMatrixFromFlowRateStartTranspose = new SparseMatrix(0, 0);
    private Matrix<double> _incidenceMatrixFromFlowRateEndTranspose = new SparseMatrix(0, 0);

    private Vector<double> _arcFlowRates = new DenseVector(0);
    private Vector<double> _functions = new DenseVector(0);
    private Vector<double> _flowRateDerivative = new DenseVector(0);
    private SparseMatrix _functionPressureStartDerivative = new(0, 0);
    private SparseMatrix _functionPressureEndDerivative = new(0, 0);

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
    /// Вблизи нулевого расхода модель может предоставить секущую через <see cref="IZeroFlowLinearization"/>.
    /// При двух заданных давлениях и нулевой невязке поправка не нужна.
    /// Для сходимости проверяются невязки и поправки давлений и расходов.
    /// Каждая поправка по свободным давлениям требует LU-разложения узловой матрицы.
    /// При отказе или отмене исходные расчётные состояния восстанавливаются.
    /// Один экземпляр решателя предназначен для последовательных вызовов.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Недопустимые допуски, модель дуги не поддерживает <see cref="IHydraulicSolver"/>, у дуги или узла нет модели,
    /// в связной компоненте нет узла с заданным давлением, задан неконечный расход или неположительное давление,
    /// на концах дуги разные температуры или составы, состав не привязан к модели среды или несовместим с её каталогом.
    /// </exception>
    /// <exception cref="InvalidOperationException">Не удалось вычислить допустимую поправку или достичь заданной точности.</exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён через <paramref name="token"/>.</exception>
    public void Solve(Graph graph, HydraulicOptions? options = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        options ??= new HydraulicOptions();
        ValidateOptions(options);

        Initialize(graph);
        CheckPressureBoundaries();
        CloneConditionsFromGraph();

        var original = GraphSnapshot.Capture(graph);

        try
        {
            UpdateArcConditions();
            SolveHydraulic(options, token);
            token.ThrowIfCancellationRequested();
            UpdateNodeConditions();
        }
        catch
        {
            original.Restore(graph);
            throw;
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
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Граф пуст, модель дуги не поддерживает <see cref="IHydraulicSolver"/>, у дуги или узла нет модели,
    /// у узла неизвестный тип граничного условия, на концах дуги разные температуры или составы,
    /// состав не привязан к модели среды или несовместим с её каталогом.
    /// </exception>
    public bool CheckResiduals(Graph graph, HydraulicOptions options)
    {
        Guard.IsNotNull(graph);
        ValidateOptions(options);
        return MeasureResiduals(graph).Within(options);
    }

    internal readonly record struct Residuals(double Pressure, double Mass)
    {
        public bool Within(HydraulicOptions options) =>
            Pressure <= options.PressureAccuracy && Mass <= options.FlowRateAccuracy;
    }

    internal static Residuals MeasureResiduals(Graph graph)
    {
        Guard.IsGreaterThan(graph.Nodes.Count, 0);
        var rows = IndexNodes(graph.Nodes);
        var balances = new CompensatedSum[graph.Nodes.Count];
        double pressure = 0, mass = 0;
        bool inconsistentMass = false;
        foreach (var arc in graph.Arcs)
        {
            if (arc.Model is not IHydraulicSolver equation)
                throw new ArgumentException($"Модель дуги {arc.Id} не поддерживает стационарный расчёт.");

            var inlet = arc.Model.InletFlow;
            var outlet = arc.Model.OutletFlow;
            ValidateArcState(arc.Id, inlet, outlet);
            if (arc.Start.Model is null || arc.End.Model is null)
                throw new ArgumentException($"На конце дуги {arc.Id} отсутствует модель узла.");
            pressure = Math.Max(pressure, Math.Abs(inlet.Pressure - arc.Start.Model.CalcFlow.Pressure));
            pressure = Math.Max(pressure, Math.Abs(outlet.Pressure - arc.End.Model.CalcFlow.Pressure));

            // Unequal or non-finite end rates make the mass residual infinite, while the remaining
            // arcs are still traversed so that the pressure diagnostics stay complete.
            if (inlet.MassFlowRate != outlet.MassFlowRate || !double.IsFinite(inlet.MassFlowRate))
            {
                inconsistentMass = true;
                continue;
            }
            pressure = Math.Max(pressure, Math.Abs(equation.SolveHydraulic().Factor));
            AddArcFlow(balances, rows, arc, inlet.MassFlowRate);
        }

        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            var model = node.Model ?? throw new ArgumentException($"У узла {node.Id} отсутствует модель.");
            if (model.BorderType == NodeBorderType.Pressure)
                pressure = Math.Max(pressure, Math.Abs(model.CalcFlow.Pressure - model.Flow.Pressure));
            else if (model.BorderType != NodeBorderType.MassFlowRate)
                throw new ArgumentException($"У узла {node.Id} неизвестный тип граничного условия.");
            balances[i].Add(model.BorderType == NodeBorderType.Pressure
                ? model.CalcFlow.MassFlowRate : model.Flow.MassFlowRate);
            mass = Math.Max(mass, Math.Abs(balances[i].Value));
        }
        return new(pressure, inconsistentMass ? double.PositiveInfinity : mass);
    }

    private void CheckPressureBoundaries()
    {
        Guard.IsGreaterThan(NodesCount, 0);
        var neighbors = Nodes.ToDictionary(node => node, _ => new List<Node>());
        foreach (var arc in Arcs)
        {
            neighbors[arc.Start].Add(arc.End);
            neighbors[arc.End].Add(arc.Start);
        }

        var visited = Nodes.Where(node => !_knownFlowRows.ContainsKey(node)).ToHashSet();
        var pending = new Queue<Node>(visited);
        while (pending.TryDequeue(out var node))
        {
            foreach (var neighbor in neighbors[node])
                if (visited.Add(neighbor))
                    pending.Enqueue(neighbor);
        }

        var unanchored = Nodes.FirstOrDefault(node => !visited.Contains(node));
        if (unanchored is not null)
            throw new ArgumentException($"В компоненте узла {unanchored.Id} нет заданного давления.");
    }

    private void CloneConditionsFromGraph()
    {
        for (var index = 0; index < NodesCount; index++)
        {
            var node = Nodes[index];
            var condition = node.Model!.Flow;
            var pressure = condition.Pressure;
            if (_knownFlowRows.TryGetValue(node, out var row))
            {
                pressure = node.Model.CalcFlow.Pressure;

                if (!double.IsFinite(condition.MassFlowRate))
                    throw new ArgumentException($"У узла {node.Id} задан неконечный расход.");

                NodePressureFromFlowRate[row] = pressure;
                NodeFlowRateFromFlowRate[row] = condition.MassFlowRate;
            }

            if (!double.IsFinite(pressure) || pressure <= 0)
                throw new ArgumentException($"У узла {node.Id} требуется положительное конечное давление.");

            NodesPressure[index] = pressure;
        }

        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            if (arc.Model is not IHydraulicSolver)
                throw new ArgumentException($"Модель дуги {arc.Id} не поддерживает стационарный расчёт.");

            var inlet = arc.Model.InletFlow;
            var outlet = arc.Model.OutletFlow;
            ValidateArcState(arc.Id, inlet, outlet);

            var flowRate = inlet.MassFlowRate;
            if (!double.IsFinite(flowRate))
                throw new ArgumentException($"У дуги {arc.Id} задан неконечный начальный расход.");

            _arcFlowRates[index] = flowRate;
        }
    }

    private static bool SameComposition(Flow inlet, Flow outlet)
    {
        if (ReferenceEquals(inlet.Mixture, outlet.Mixture))
            return true;

        var first = inlet.Mixture?.Fractions;
        var second = outlet.Mixture?.Fractions;
        return first is not null && second is not null && first.Count == second.Count &&
               first.All(pair => second.TryGetValue(pair.Key, out var fraction) && fraction == pair.Value);
    }

    private static void ValidateArcState(long arcId, Flow inlet, Flow outlet)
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

    private void SolveHydraulic(HydraulicOptions options, CancellationToken token)
    {
        var smallStep = false;
        for (var iteration = 0; ; iteration++)
        {
            token.ThrowIfCancellationRequested();

            CalculateArcsParameters();
            var flowRateBalance = GetFlowRateBalance();
            var balanced = ResidualsWithinTolerance(options, flowRateBalance);
            if (balanced && (smallStep || (_functions.All(f => f == 0) && flowRateBalance.All(r => r == 0))))
                return;

            if (iteration == options.MaxIterations && !balanced)
                break;

            var inverseJacobian = GetInverseJacobian(options);
            var pressureDerivatives = GetPressureDerivatives();
            var pressureCorrection = NodesWithKnownFlowCount == 0
                ? new DenseVector(0)
                : MatrixSolver.SolveLU(GetLeftSide(inverseJacobian, pressureDerivatives),
                    GetRightSide(flowRateBalance, inverseJacobian));

            var flowCorrection = GetFlowCorrection(pressureCorrection, pressureDerivatives, inverseJacobian);
            smallStep = CorrectionsWithinTolerance(pressureCorrection, NodePressureFromFlowRate,
                            options.PressureAccuracy, options.RelativeAccuracy) &&
                        CorrectionsWithinTolerance(flowCorrection, _arcFlowRates,
                            options.FlowRateAccuracy, options.RelativeAccuracy);

            // На пределе разрешаем проверить следующую поправку без изменения состояния.
            if (iteration == options.MaxIterations)
            {
                if (smallStep)
                    return;
                break;
            }

            CorrectPressures(pressureCorrection);
            CorrectFlowRate(flowCorrection);
            UpdateArcConditions();
        }

        throw new InvalidOperationException($"МГГ не достиг заданной точности. Лимит итераций: {options.MaxIterations}.");
    }

    private void CalculateArcsParameters()
    {
        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            var model = (IHydraulicSolver)arc.Model!;
            var parameters = model.SolveHydraulic();
            if (!double.IsFinite(parameters.Factor) ||
                !double.IsFinite(parameters.InletPressureDerivative) ||
                !double.IsFinite(parameters.OutletPressureDerivative) ||
                !double.IsFinite(parameters.FlowRateDerivative))
            {
                throw new InvalidOperationException($"У дуги {arc.Id} неконечная невязка или производная.");
            }

            _functions[index] = parameters.Factor;
            _functionPressureStartDerivative[index, index] = parameters.InletPressureDerivative;
            _functionPressureEndDerivative[index, index] = parameters.OutletPressureDerivative;
            _flowRateDerivative[index] = parameters.FlowRateDerivative;
        }
    }

    private SparseMatrix GetInverseJacobian(HydraulicOptions options)
    {
        var inverseJacobian = new SparseMatrix(ArcsCount, ArcsCount);
        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            var fixedPressures = !_knownFlowRows.ContainsKey(arc.Start) && !_knownFlowRows.ContainsKey(arc.End);
            var residual = Math.Abs(_functions[index]);
            var slope = _flowRateDerivative[index];
            if (fixedPressures && residual == 0)
                continue;

            // В тупиковой ветви после поправки может остаться численный шум вместо точного нуля.
            // Обратная касательная тогда подавляет вклады соседних дуг в узловую матрицу.
            var nearZero = fixedPressures
                ? slope == 0 && _arcFlowRates[index] == 0
                : Math.Abs(_arcFlowRates[index]) <= options.FlowRateAccuracy;
            if (nearZero)
            {
                // Масштаб округления давлений ограничивает точность гидростатического баланса.
                // Полный допуск по давлению здесь скрыл бы реальные малые расходы.
                var pressure = Math.Max(arc.Model!.InletFlow.Pressure, arc.Model.OutletFlow.Pressure);
                var roundoff = Math.Max(double.Epsilon, Math.ScaleB(pressure, -53));
                if (fixedPressures && residual <= Math.Min(options.PressureAccuracy, roundoff))
                    continue;

                if (arc.Model is IZeroFlowLinearization model)
                    slope = model.GetZeroFlowSlope(Math.Max(residual, roundoff));
            }

            var inverseDerivative = 1.0 / slope;
            if (!double.IsFinite(inverseDerivative) || inverseDerivative == 0)
                throw new InvalidOperationException($"У дуги {Arcs[index].Id} нельзя обратить производную по расходу.");

            inverseJacobian[index, index] = inverseDerivative;
        }

        return inverseJacobian;
    }

    private Matrix<double> GetPressureDerivatives()
    {
        var start = _functionPressureStartDerivative * _incidenceMatrixFromFlowRateStartTranspose;
        var end = _functionPressureEndDerivative * _incidenceMatrixFromFlowRateEndTranspose;
        return start + end;
    }

    // Как в FlowOrientation, складываем знаковые вклады в порядке дуг, затем внешнюю подачу.
    private static void AddArcFlow(CompensatedSum[] sums, Dictionary<Node, int> rows, Arc arc, double rate)
    {
        if (arc.Start == arc.End)
            return;
        sums[rows[arc.Start]].Add(-rate);
        sums[rows[arc.End]].Add(rate);
    }

    private CompensatedSum[] SumArcFlows()
    {
        var sums = new CompensatedSum[NodesCount];
        for (int i = 0; i < ArcsCount; i++)
            AddArcFlow(sums, _nodeRows, Arcs[i], _arcFlowRates[i]);
        return sums;
    }

    private Vector<double> GetFlowRateBalance()
    {
        var sums = SumArcFlows();
        var balance = new DenseVector(NodesWithKnownFlowCount);
        for (int row = 0; row < NodesWithKnownFlowCount; row++)
        {
            var sum = sums[_nodeRows[NodesWithKnownFlow[row]]];
            sum.Add(NodeFlowRateFromFlowRate[row]);
            balance[row] = sum.Value;
        }
        return balance;
    }

    private Vector<double> GetRightSide(Vector<double> flowRateBalance, Matrix<double> inverseJacobian) =>
        flowRateBalance - _incidenceMatrixFromFlowRate * (inverseJacobian * _functions);

    private Matrix<double> GetLeftSide(Matrix<double> inverseJacobian, Matrix<double> pressureDerivatives) =>
        _incidenceMatrixFromFlowRate * inverseJacobian * pressureDerivatives;

    private Vector<double> GetFlowCorrection(Vector<double> pressureCorrection, Matrix<double> pressureDerivatives,
        Matrix<double> inverseJacobian) =>
        -(inverseJacobian * (_functions + pressureDerivatives * pressureCorrection));

    private void CorrectPressures(Vector<double> pressureCorrection)
    {
        NodePressureFromFlowRate += pressureCorrection;
        for (var row = 0; row < NodesWithKnownFlowCount; row++)
        {
            var node = NodesWithKnownFlow[row];
            var pressure = NodePressureFromFlowRate[row];
            if (!double.IsFinite(pressure) || pressure <= 0)
                throw new InvalidOperationException($"Поправка дала недопустимое давление в узле {node.Id}.");

            NodesPressure[_nodeRows[node]] = pressure;
        }
    }

    private void CorrectFlowRate(Vector<double> flowCorrection)
    {
        _arcFlowRates += flowCorrection;
        if (_arcFlowRates.Any(flowRate => !double.IsFinite(flowRate)))
            throw new InvalidOperationException("Поправка дала неконечный расход.");
    }

    private bool ResidualsWithinTolerance(HydraulicOptions options, Vector<double> flowRateBalance) =>
        _functions.All(factor => Math.Abs(factor) <= options.PressureAccuracy) &&
        flowRateBalance.All(balance => Math.Abs(balance) <= options.FlowRateAccuracy);

    private static bool CorrectionsWithinTolerance(Vector<double> corrections, Vector<double> values,
        double absolute, double relative)
    {
        for (var i = 0; i < corrections.Count; i++)
            if (!double.IsFinite(corrections[i]) || Math.Abs(corrections[i]) > absolute + relative * Math.Abs(values[i]))
                return false;

        return true;
    }

    private void UpdateNodeConditions()
    {
        var sums = SumArcFlows();

        for (var index = 0; index < NodesCount; index++)
        {
            var model = Nodes[index].Model!;
            // Для заданного расхода невязка проверена отдельно, само задание не округляем до −BG.
            var flow = model.BorderType == NodeBorderType.Pressure ? -sums[index].Value : model.Flow.MassFlowRate;
            if (!double.IsFinite(flow))
                throw new InvalidOperationException("Расчёт дал неконечный внешний расход.");
            model.CalcFlow = model.CalcFlow with { Pressure = NodesPressure[index], MassFlowRate = flow };
        }
    }

    private void UpdateArcConditions()
    {
        for (var index = 0; index < ArcsCount; index++)
        {
            var arc = Arcs[index];
            var flowRate = _arcFlowRates[index];
            var model = arc.Model!;
            model.InletFlow = model.InletFlow with
            {
                Pressure = NodesPressure[_nodeRows[arc.Start]], MassFlowRate = flowRate
            };
            model.OutletFlow = model.OutletFlow with
            {
                Pressure = NodesPressure[_nodeRows[arc.End]], MassFlowRate = flowRate
            };
        }
    }

    /// <summary>Сохраняет порядок элементов графа, выделяет узлы с заданным расходом и создаёт рабочие векторы.</summary>
    /// <param name="graph">Граф с расчётной моделью у каждого узла и каждой дуги.</param>
    /// <remarks>Время и дополнительная память пропорциональны числу узлов и дуг.</remarks>
    /// <exception cref="ArgumentException">Отсутствует модель или указан неизвестный тип граничного условия.</exception>
    internal void Initialize(Graph graph)
    {
        Guard.IsNotNull(graph);

        var nodes = graph.Nodes.ToArray();
        var arcs = graph.Arcs.ToArray();
        var nodesWithKnownFlow = new List<Node>();
        for (var index = 0; index < nodes.Length; index++)
        {
            var node = nodes[index];
            var model = node.Model ?? throw new ArgumentException($"У узла {node.Id} отсутствует расчётная модель.", nameof(graph));
            switch (model.BorderType)
            {
                case NodeBorderType.MassFlowRate:
                    nodesWithKnownFlow.Add(node);
                    break;
                case NodeBorderType.Pressure:
                    break;
                default:
                    throw new ArgumentException($"У узла {node.Id} неизвестный тип граничного условия.", nameof(graph));
            }
        }

        foreach (var arc in arcs)
        {
            if (arc.Model is null)
                throw new ArgumentException($"У дуги {arc.Id} отсутствует расчётная модель.", nameof(graph));
        }

        Nodes = nodes;
        Arcs = arcs;
        NodesWithKnownFlow = nodesWithKnownFlow;

        _nodeRows = IndexNodes(Nodes);
        _knownFlowRows = IndexNodes(NodesWithKnownFlow);

        NodesPressure = new DenseVector(NodesCount);
        NodePressureFromFlowRate = new DenseVector(NodesWithKnownFlowCount);
        NodeFlowRateFromFlowRate = new DenseVector(NodesWithKnownFlowCount);

        var start = GetIncidenceMatrixStart(fromFlowRate: true);
        var end = GetIncidenceMatrixEnd(fromFlowRate: true);
        _incidenceMatrixFromFlowRate = end - start;
        _incidenceMatrixFromFlowRateStartTranspose = start.Transpose();
        _incidenceMatrixFromFlowRateEndTranspose = end.Transpose();

        _arcFlowRates = new DenseVector(ArcsCount);
        _functions = new DenseVector(ArcsCount);
        _flowRateDerivative = new DenseVector(ArcsCount);
        _functionPressureStartDerivative = new SparseMatrix(ArcsCount, ArcsCount);
        _functionPressureEndDerivative = new SparseMatrix(ArcsCount, ArcsCount);
    }

    /// <summary>Строит разреженную матрицу инцидентности с −1 в начале дуги и +1 в конце.</summary>
    /// <param name="fromFlowRate">Если задано <see langword="true"/>, включает только строки <see cref="NodesWithKnownFlow"/>.</param>
    /// <remarks>Петля даёт нулевой столбец. Матрица строится разностью двух разреженных матриц выбора концов.</remarks>
    internal Matrix<double> GetIncidenceMatrix(bool fromFlowRate = false) =>
        GetIncidenceMatrixEnd(fromFlowRate) - GetIncidenceMatrixStart(fromFlowRate);

    /// <summary>Строит разреженную матрицу выбора начальных узлов с +1 в начале каждой дуги.</summary>
    /// <param name="fromFlowRate">Если задано <see langword="true"/>, включает только строки <see cref="NodesWithKnownFlow"/>.</param>
    internal SparseMatrix GetIncidenceMatrixStart(bool fromFlowRate = false) =>
        GetEndpointMatrix(fromFlowRate, useStart: true);

    /// <summary>Строит разреженную матрицу выбора конечных узлов с +1 в конце каждой дуги.</summary>
    /// <param name="fromFlowRate">Если задано <see langword="true"/>, включает только строки <see cref="NodesWithKnownFlow"/>.</param>
    internal SparseMatrix GetIncidenceMatrixEnd(bool fromFlowRate = false) =>
        GetEndpointMatrix(fromFlowRate, useStart: false);

    private SparseMatrix GetEndpointMatrix(bool fromFlowRate, bool useStart)
    {
        var rows = fromFlowRate ? _knownFlowRows : _nodeRows;
        var entries = new List<(int Row, int Column, double Value)>(ArcsCount);
        for (var column = 0; column < ArcsCount; column++)
        {
            var arc = Arcs[column];
            var node = useStart ? arc.Start : arc.End;
            if (rows.TryGetValue(node, out var row))
                entries.Add((row, column, 1.0));
        }

        return SparseMatrix.OfIndexed(rows.Count, ArcsCount, entries);
    }

    private static Dictionary<Node, int> IndexNodes(IReadOnlyList<Node> nodes)
    {
        var rows = new Dictionary<Node, int>(nodes.Count);
        for (var row = 0; row < nodes.Count; row++)
            rows.Add(nodes[row], row);

        return rows;
    }
}
