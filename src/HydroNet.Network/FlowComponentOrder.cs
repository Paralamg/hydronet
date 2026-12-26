using CommunityToolkit.Diagnostics;

namespace HydroNet.Network;

/// <summary>Повторно строит порядок <see cref="FlowComponents.Order"/> для одного графа в выделенных заранее буферах.</summary>
/// <remarks>Граф не должен меняться в течение жизни экземпляра.</remarks>
internal sealed class FlowComponentOrder
{
    private readonly int[] _starts;
    private readonly int[] _ends;
    private readonly List<int>[] _outgoing;
    private readonly List<int>[] _incoming;
    private readonly int[][] _singles;
    private readonly bool[] _visited;
    private readonly List<int> _finishOrder;
    private readonly Stack<(int Node, int NextNeighbor)> _path = new();
    private readonly Stack<int> _stack = new();
    private readonly List<int> _component = [];
    private readonly List<int[]> _components;

    /// <summary>Выделяет O(N + M) памяти для графа с N узлами и M дугами.</summary>
    /// <param name="graph">Исходный граф.</param>
    public FlowComponentOrder(Graph graph)
    {
        Guard.IsNotNull(graph);
        int nodeCount = graph.Nodes.Count;
        var indices = new Dictionary<Node, int>(nodeCount);
        _outgoing = new List<int>[nodeCount];
        _incoming = new List<int>[nodeCount];
        _singles = new int[nodeCount][];
        for (int i = 0; i < nodeCount; i++)
        {
            indices.Add(graph.Nodes[i], i);
            _outgoing[i] = [];
            _incoming[i] = [];
            _singles[i] = [i];
        }

        _starts = new int[graph.Arcs.Count];
        _ends = new int[graph.Arcs.Count];
        for (int i = 0; i < _starts.Length; i++)
        {
            _starts[i] = indices[graph.Arcs[i].Start];
            _ends[i] = indices[graph.Arcs[i].End];
        }

        _visited = new bool[nodeCount];
        _finishOrder = new List<int>(nodeCount);
        _components = new List<int[]>(nodeCount);
    }

    /// <summary>Индексы узлов <see cref="Arc.Start"/> в порядке дуг.</summary>
    public IReadOnlyList<int> Starts => _starts;

    /// <summary>Индексы узлов <see cref="Arc.End"/> в порядке дуг.</summary>
    public IReadOnlyList<int> Ends => _ends;

    /// <summary>Строит порядок компонент, как <see cref="FlowComponents.Order"/>.</summary>
    /// <param name="signs">Знаки расходов в порядке <see cref="Graph.Arcs"/>.</param>
    /// <returns>Компоненты в топологическом порядке; список действителен до следующего вызова.</returns>
    /// <remarks>O(N + M) времени. Новая память нужна только для компонент из нескольких узлов.</remarks>
    public IReadOnlyList<int[]> Build(IReadOnlyList<int> signs)
    {
        Guard.IsNotNull(signs);
        Guard.IsEqualTo(signs.Count, _starts.Length, nameof(signs));
        for (int i = 0; i < _outgoing.Length; i++)
        {
            _outgoing[i].Clear();
            _incoming[i].Clear();
        }

        for (int i = 0; i < _starts.Length; i++)
        {
            int sign = signs[i];
            Guard.IsBetweenOrEqualTo(sign, -1, 1, nameof(signs));
            if (sign == 0)
                continue;

            var (from, to) = sign > 0 ? (_starts[i], _ends[i]) : (_ends[i], _starts[i]);
            _outgoing[from].Add(to);
            _incoming[to].Add(from);
        }

        FindFinishOrder();
        CollectComponents();
        return _components;
    }

    private void FindFinishOrder()
    {
        _finishOrder.Clear();
        Array.Clear(_visited);
        for (int root = 0; root < _outgoing.Length; root++)
        {
            if (_visited[root])
                continue;

            _visited[root] = true;
            _path.Push((root, 0));
            while (_path.TryPop(out var frame))
            {
                var neighbors = _outgoing[frame.Node];
                if (frame.NextNeighbor == neighbors.Count)
                {
                    _finishOrder.Add(frame.Node);
                    continue;
                }

                _path.Push((frame.Node, frame.NextNeighbor + 1));
                int next = neighbors[frame.NextNeighbor];
                if (_visited[next])
                    continue;

                _visited[next] = true;
                _path.Push((next, 0));
            }
        }
    }

    private void CollectComponents()
    {
        _components.Clear();
        Array.Clear(_visited);
        for (int i = _finishOrder.Count - 1; i >= 0; i--)
        {
            int root = _finishOrder[i];
            if (_visited[root])
                continue;

            _visited[root] = true;
            _stack.Push(root);
            while (_stack.TryPop(out int node))
            {
                _component.Add(node);
                foreach (int previous in _incoming[node])
                {
                    if (_visited[previous])
                        continue;

                    _visited[previous] = true;
                    _stack.Push(previous);
                }
            }

            _components.Add(_component.Count == 1 ? _singles[root] : _component.ToArray());
            _component.Clear();
        }
    }
}
