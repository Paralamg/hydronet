using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;

namespace HydroNet.Solvers;

/// <summary>Подготавливает граф и рабочие данные для стационарного гидравлического расчёта.</summary>
public sealed class StaticSolver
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

    /// <summary>Вектор внешних приведённых расходов в м³/с в порядке <see cref="Nodes"/>. Подача в сеть положительна.</summary>
    private Vector<double> NodesFlowRate { get; set; } = new DenseVector(0);

    /// <summary>Вектор абсолютных давлений в Па в порядке <see cref="NodesWithKnownFlow"/>.</summary>
    private Vector<double> NodePressureFromFlowRate { get; set; } = new DenseVector(0);

    /// <summary>Вектор заданных приведённых расходов в м³/с в порядке <see cref="NodesWithKnownFlow"/>. Подача в сеть положительна.</summary>
    private Vector<double> NodeFlowRateFromFlowRate { get; set; } = new DenseVector(0);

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
                case NodeBorderType.StandardVolumetricFlowRate:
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
        NodesFlowRate = new DenseVector(NodesCount);
        NodePressureFromFlowRate = new DenseVector(NodesWithKnownFlowCount);
        NodeFlowRateFromFlowRate = new DenseVector(NodesWithKnownFlowCount);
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
