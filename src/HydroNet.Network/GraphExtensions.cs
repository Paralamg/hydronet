using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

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

    /// <summary>Применяет список управляющих действий целиком или не применяет совсем.</summary>
    /// <param name="graph">Граф с моделями объектов.</param>
    /// <param name="actions">Действия в порядке применения; для одной величины остаётся последнее.</param>
    /// <returns>
    /// Обратные действия в обратном порядке: их применение тем же методом восстанавливает прежнее управление.
    /// </returns>
    /// <remarks>
    /// <see cref="IArcAction"/> ищет дугу, <see cref="INodeAction"/> — узел с идентификатором
    /// <see cref="IModelAction.TargetId"/>. При ошибке уже применённые действия отменяются, затем исключение
    /// передаётся дальше. Ошибка одного обратного действия не останавливает отмену остальных. Расчётное состояние
    /// не меняется. Затраты O(K) для K действий.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Граф или список равен <see langword="null"/>.</exception>
    /// <exception cref="KeyNotFoundException">В графе нет узла или дуги с идентификатором действия.</exception>
    /// <exception cref="ArgumentException">
    /// Действие равно <see langword="null"/> или неизвестного вида, у объекта нет модели, модель другого типа
    /// или значение недопустимо.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Действие вернуло <see langword="null"/> вместо обратного. Остальные действия отменены, а изменение, внесённое
    /// этим действием, отменить нельзя.
    /// </exception>
    /// <exception cref="AggregateException">
    /// При отмене часть обратных действий завершилась ошибкой, и их объекты могли остаться изменёнными. Первым идёт
    /// исходное исключение, за ним — ошибки отмены.
    /// </exception>
    public static IReadOnlyList<IModelAction> Apply(this Graph graph, IReadOnlyList<IModelAction> actions)
    {
        Guard.IsNotNull(graph);
        Guard.IsNotNull(actions);

        var undo = new List<IModelAction>(actions.Count);
        try
        {
            foreach (var action in actions)
                undo.Add(ApplyOne(graph, action) ?? throw new InvalidOperationException(
                    $"Действие {action.GetType().Name} над объектом {action.TargetId} не вернуло обратное действие."));
        }
        catch (Exception error)
        {
            undo.Reverse();
            graph.Rollback(undo, error);
            throw;
        }

        undo.Reverse();
        return undo;
    }

    /// <summary>Отменяет действия после ошибки: выполняет все обратные действия, даже если часть из них отказала.</summary>
    /// <param name="graph">Граф с моделями объектов.</param>
    /// <param name="undo">Обратные действия в порядке применения, как их возвращает <see cref="Apply"/>.</param>
    /// <param name="cause">Ошибка, из-за которой выполняется отмена.</param>
    /// <exception cref="AggregateException">Часть обратных действий отказала; первым идёт <paramref name="cause"/>.</exception>
    internal static void Rollback(this Graph graph, IReadOnlyList<IModelAction> undo, Exception cause)
    {
        List<Exception>? errors = null;
        foreach (var action in undo)
        {
            try
            {
                ApplyOne(graph, action);
            }
            catch (Exception error)
            {
                (errors ??= [cause]).Add(error);
            }
        }

        if (errors is not null)
            throw new AggregateException("Управляющие действия отменены не полностью.", errors);
    }

    private static IModelAction? ApplyOne(Graph graph, IModelAction action)
    {
        switch (action)
        {
            case IArcAction arcAction:
                if (!graph.TryGetArc(action.TargetId, out var arc))
                    throw new KeyNotFoundException($"В графе нет дуги {action.TargetId} для действия {action.GetType().Name}.");
                return arcAction.Apply(arc.Model ??
                    throw new ArgumentException($"У дуги {arc.Id} нет модели для действия {action.GetType().Name}."));
            case INodeAction nodeAction:
                if (!graph.TryGetNode(action.TargetId, out var node))
                    throw new KeyNotFoundException($"В графе нет узла {action.TargetId} для действия {action.GetType().Name}.");
                return nodeAction.Apply(node.Model ??
                    throw new ArgumentException($"У узла {node.Id} нет модели для действия {action.GetType().Name}."));
            case null:
                throw new ArgumentException("Список действий содержит null.");
            default:
                throw new ArgumentException(
                    $"Действие {action.GetType().Name} не относится ни к дуге, ни к узлу.");
        }
    }
}
