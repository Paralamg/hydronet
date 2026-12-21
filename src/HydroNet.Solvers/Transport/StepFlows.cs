using CommunityToolkit.Diagnostics;
using HydroNet.Network;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Transport;

/// <summary>Переиспользуемые буферы расходов принятого слоя и масс переноса за внутренний шаг.</summary>
internal sealed class StepFlows
{
    private readonly double[] _startRates;
    private readonly double[] _endRates;
    private readonly double[] _externalRates;
    private readonly CompensatedSum[] _previousBalance;
    private readonly Dictionary<Node, int> _nodeIndices;
    private readonly bool[] _wave;
    private bool _captured;
    private double _duration;

    /// <summary>Выделяет O(N + M) памяти для графа с N узлами и M дугами.</summary>
    /// <param name="graph">Граф с неизменным порядком узлов и дуг на время использования буферов.</param>
    /// <param name="waveIds">Идентификаторы дуг, моделируемых волновыми трубами.</param>
    public StepFlows(Graph graph, IReadOnlySet<long> waveIds)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(waveIds);
        Graph = graph;
        int arcCount = graph.Arcs.Count;
        int nodeCount = graph.Nodes.Count;
        _startRates = new double[arcCount];
        _endRates = new double[arcCount];
        _externalRates = new double[nodeCount];
        _previousBalance = new CompensatedSum[nodeCount];
        _nodeIndices = new Dictionary<Node, int>(nodeCount);
        _wave = new bool[arcCount];
        StartMass = new double[arcCount];
        EndMass = new double[arcCount];
        ExternalMass = new double[nodeCount];

        for (int i = 0; i < nodeCount; i++)
            _nodeIndices.Add(graph.Nodes[i], i);
        for (int i = 0; i < arcCount; i++)
            _wave[i] = waveIds.Contains(graph.Arcs[i].Id);
    }

    /// <summary>Граф с исходным порядком узлов и дуг.</summary>
    public Graph Graph { get; }

    /// <summary>Масса через начало дуги, кг, знак положителен от начала к концу.</summary>
    public double[] StartMass { get; }

    /// <summary>Масса через конец дуги, кг, знак положителен от начала к концу.</summary>
    public double[] EndMass { get; }

    /// <summary>Внешняя масса узла, кг, подача в узел положительна.</summary>
    public double[] ExternalMass { get; }

    /// <summary>Снимает оба концевых расхода дуг и внешние расходы узлов до гидравлического шага.</summary>
    public void Capture()
    {
        _captured = false;
        _duration = 0;
        for (int i = 0; i < _startRates.Length; i++)
            CaptureArc(i);

        for (int i = 0; i < _externalRates.Length; i++)
        {
            var node = Graph.Nodes[i];
            var model = node.Model ?? throw new InvalidOperationException($"Узел {node.Id} не имеет модели.");
            _externalRates[i] = model.CalcFlow.MassFlowRate;
        }

        _captured = true;
    }

    /// <summary>Вычисляет интегралы расходов методом трапеций после гидравлического шага.</summary>
    /// <param name="dt">Продолжительность внутреннего шага, с.</param>
    public void Complete(double dt)
    {
        Guard.IsTrue(double.IsFinite(dt) && dt > 0, nameof(dt));
        if (!_captured)
            throw new InvalidOperationException("Начальные расходы внутреннего шага не сохранены.");

        for (int i = 0; i < StartMass.Length; i++)
            IntegrateArc(i, dt);

        for (int i = 0; i < ExternalMass.Length; i++)
        {
            var node = Graph.Nodes[i];
            ExternalMass[i] = Integrate(dt, _externalRates[i], node.Model!.CalcFlow.MassFlowRate, node.Id, "узла");
        }

        _captured = false;
        _duration = dt;
    }

    internal void CaptureArc(int i)
    {
        var arc = Graph.Arcs[i];
        var model = arc.Model ?? throw new InvalidOperationException($"Дуга {arc.Id} не имеет модели.");
        _startRates[i] = model.InletFlow.MassFlowRate;
        _endRates[i] = model.OutletFlow.MassFlowRate;
    }

    internal void IntegrateArc(int i, double dt)
    {
        var arc = Graph.Arcs[i];
        var model = arc.Model!;
        var start = model.InletFlow.MassFlowRate;
        var end = model.OutletFlow.MassFlowRate;
        StartMass[i] = Integrate(dt, _startRates[i], start, arc.Id, "начала дуги");
        EndMass[i] = Integrate(dt, _endRates[i], end, arc.Id, "конца дуги");
    }

    // Однородной сети не требуется сборка баланса для узлового смешения.
    internal void PrepareBalance(double dt)
    {
        if (_duration != dt)
            throw new InvalidOperationException("Для этого шага нет завершённого интеграла расходов.");
        Array.Clear(_previousBalance);
        for (int i = 0; i < _startRates.Length; i++)
        {
            var arc = Graph.Arcs[i];
            if (arc.Start != arc.End || _startRates[i] != _endRates[i])
            {
                _previousBalance[_nodeIndices[arc.Start]].Add(-_startRates[i]);
                _previousBalance[_nodeIndices[arc.End]].Add(_endRates[i]);
            }
        }
        for (int i = 0; i < _externalRates.Length; i++)
            _previousBalance[i].Add(_externalRates[i]);
    }

    /// <summary>Признак волновой дуги по её индексу в графе.</summary>
    internal bool IsWave(int arcIndex) => _wave[arcIndex];

    /// <summary>Подписанная невязка предыдущего принятого слоя по индексу узла, кг/с.</summary>
    internal double PreviousBalance(int nodeIndex) => _previousBalance[nodeIndex].Value;

    private static double Integrate(double dt, double oldRate, double newRate, long id, string location)
    {
        double mass = 0.5 * dt * (oldRate + newRate);
        if (!double.IsFinite(mass))
            throw new InvalidOperationException($"Неконечный интеграл массового расхода {location} {id}.");

        return mass;
    }
}
