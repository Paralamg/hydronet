using CommunityToolkit.Diagnostics;

namespace HydroNet.Network;

/// <summary>Методы расширения для <see cref="Graph"/>.</summary>
public static class GraphExtensions
{
    /// <summary>Строит матрицу инцидентности ориентированного графа.</summary>
    /// <param name="graph">Граф, для которого строится матрица.</param>
    /// <returns>Плотная целочисленная матрица с одной строкой на узел и одним столбцом на дугу.</returns>
    /// <remarks>
    /// Строки соответствуют <see cref="Graph.Nodes"/>, а столбцы — <see cref="Graph.Arcs"/> в порядке добавления.
    /// Каждая дуга даёт <c>-1</c> в строке узла <see cref="Arc.Start"/> и <c>+1</c> в строке узла <see cref="Arc.End"/>.
    /// Петля даёт нулевой столбец.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Параметр <paramref name="graph"/> равен <see langword="null"/>.</exception>
    public static int[,] BuildIncidenceMatrix(this Graph graph)
    {
        Guard.IsNotNull(graph);

        var rows = new Dictionary<Node, int>(graph.Nodes.Count);
        for (int row = 0; row < graph.Nodes.Count; row++)
            rows.Add(graph.Nodes[row], row);

        var matrix = new int[rows.Count, graph.Arcs.Count];
        for (int column = 0; column < graph.Arcs.Count; column++)
        {
            var arc = graph.Arcs[column];
            matrix[rows[arc.Start], column]--;
            matrix[rows[arc.End], column]++;
        }

        return matrix;
    }
}
