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
        return new FlowComponentOrder(graph).Build(signs);
    }
}
