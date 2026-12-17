using CommunityToolkit.Diagnostics;

namespace HydroNet.Network;

/// <summary>Выделяет сильно связанные компоненты графа с учётом направления потока.</summary>
public static class FlowComponents
{
    /// <summary>Возвращает сильно связанные компоненты в топологическом порядке от источников к стокам.</summary>
    /// <param name="graph">Исходный граф.</param>
    /// <param name="signs">
    /// Знаки расходов в порядке <see cref="Graph.Arcs"/>. Значение <c>+1</c> направляет поток
    /// от <see cref="Arc.Start"/> к <see cref="Arc.End"/>, <c>-1</c> направляет его обратно,
    /// <c>0</c> исключает дугу из обхода.
    /// </param>
    /// <returns>Массивы индексов в <see cref="Graph.Nodes"/> по одной записи на компоненту, включая изолированные узлы.</returns>
    /// <remarks>
    /// Два итеративных обхода Косарайю занимают O(N + M) времени и памяти для N узлов и M дуг.
    /// Порядок узлов внутри компоненты не задан.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Один из параметров равен <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Число знаков отличается от числа дуг.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Знак выходит за пределы от <c>-1</c> до <c>+1</c>.</exception>
    public static IReadOnlyList<int[]> Order(Graph graph, IReadOnlyList<int> signs)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(signs);
        Guard.IsEqualTo(signs.Count, graph.Arcs.Count, nameof(signs));

        int nodeCount = graph.Nodes.Count;
        var indices = new Dictionary<Node, int>(nodeCount);
        var outgoing = new List<int>[nodeCount];
        var incoming = new List<int>[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            indices.Add(graph.Nodes[i], i);
            outgoing[i] = [];
            incoming[i] = [];
        }

        for (int i = 0; i < signs.Count; i++)
        {
            int sign = signs[i];
            Guard.IsBetweenOrEqualTo(sign, -1, 1, nameof(signs));
            if (sign == 0)
                continue;

            var arc = graph.Arcs[i];
            int from = indices[arc.Start];
            int to = indices[arc.End];
            if (sign < 0)
                (from, to) = (to, from);

            outgoing[from].Add(to);
            incoming[to].Add(from);
        }

        var finishOrder = FindFinishOrder(outgoing);
        return CollectComponents(incoming, finishOrder);
    }

    private static List<int> FindFinishOrder(List<int>[] outgoing)
    {
        var finishOrder = new List<int>(outgoing.Length);
        var visited = new bool[outgoing.Length];
        var stack = new Stack<(int Node, int NextNeighbor)>();

        for (int root = 0; root < outgoing.Length; root++)
        {
            if (visited[root])
                continue;

            visited[root] = true;
            stack.Push((root, 0));
            while (stack.TryPop(out var frame))
            {
                var neighbors = outgoing[frame.Node];
                if (frame.NextNeighbor == neighbors.Count)
                {
                    finishOrder.Add(frame.Node);
                    continue;
                }

                stack.Push((frame.Node, frame.NextNeighbor + 1));
                int next = neighbors[frame.NextNeighbor];
                if (visited[next])
                    continue;

                visited[next] = true;
                stack.Push((next, 0));
            }
        }

        return finishOrder;
    }

    private static List<int[]> CollectComponents(List<int>[] incoming, List<int> finishOrder)
    {
        var components = new List<int[]>();
        var visited = new bool[incoming.Length];
        var stack = new Stack<int>();
        var component = new List<int>();

        for (int i = finishOrder.Count - 1; i >= 0; i--)
        {
            int root = finishOrder[i];
            if (visited[root])
                continue;

            visited[root] = true;
            stack.Push(root);
            while (stack.TryPop(out int node))
            {
                component.Add(node);
                foreach (int previous in incoming[node])
                {
                    if (visited[previous])
                        continue;

                    visited[previous] = true;
                    stack.Push(previous);
                }
            }

            components.Add(component.ToArray());
            component.Clear();
        }

        return components;
    }
}
