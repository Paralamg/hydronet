using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Network;

/// <summary>Изменяемый ориентированный граф с поддержкой параллельных дуг и петель.</summary>
/// <remarks>Идентификаторы узлов уникальны в <see cref="Nodes"/>, а идентификаторы дуг — в <see cref="Arcs"/>.</remarks>
public sealed class Graph
{
    private readonly KeyedItems<Node> _nodes = new(node => node.Id);
    private readonly KeyedItems<Arc> _arcs = new(arc => arc.Id);

    /// <summary>Создаёт пустой граф.</summary>
    public Graph()
    {
        Nodes = new ReadOnlyCollection<Node>(_nodes);
        Arcs = new ReadOnlyCollection<Arc>(_arcs);
    }

    /// <summary>Доступный только для чтения список текущих узлов в порядке добавления.</summary>
    public IReadOnlyList<Node> Nodes { get; }

    /// <summary>Доступный только для чтения список текущих дуг в порядке добавления.</summary>
    public IReadOnlyList<Arc> Arcs { get; }

    /// <summary>Добавляет узел в граф.</summary>
    /// <param name="id">Идентификатор нового узла.</param>
    /// <returns>Добавленный узел.</returns>
    /// <exception cref="ArgumentException">Узел с указанным идентификатором уже есть в графе.</exception>
    public Node AddNode(long id) => AddNode(new Node(id));

    /// <summary>Добавляет узел с указанной расчётной моделью.</summary>
    /// <param name="model">Модель узла. Её <see cref="IComputationalModel.Id"/> становится ID узла.</param>
    /// <returns>Добавленный узел со ссылкой на переданную модель.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="model"/> равна <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Узел с указанным идентификатором уже есть в графе.</exception>
    public Node AddNode(INodeModel model)
    {
        Guard.IsNotNull(model);
        return AddNode(new Node(model));
    }

    private Node AddNode(Node node)
    {
        _nodes.Add(node);
        return node;
    }

    /// <summary>Добавляет направленную дугу между существующими узлами.</summary>
    /// <param name="id">Идентификатор новой дуги.</param>
    /// <param name="startNodeId">Идентификатор начального узла.</param>
    /// <param name="endNodeId">Идентификатор конечного узла.</param>
    /// <returns>Добавленная дуга.</returns>
    /// <exception cref="KeyNotFoundException">В графе отсутствует начальный или конечный узел.</exception>
    /// <exception cref="ArgumentException">Дуга с указанным идентификатором уже есть в графе.</exception>
    public Arc AddArc(long id, long startNodeId, long endNodeId) =>
        AddArc(new Arc(id, GetNode(startNodeId), GetNode(endNodeId)));

    /// <summary>Добавляет направленную дугу с расчётной моделью между существующими узлами.</summary>
    /// <param name="model">
    /// Модель дуги. Её <see cref="IComputationalModel.Id"/> становится ID дуги.
    /// <see cref="IArcModel.InletFlow"/> относится к началу, а <see cref="IArcModel.OutletFlow"/> к концу.
    /// </param>
    /// <param name="startNodeId">Идентификатор начального узла.</param>
    /// <param name="endNodeId">Идентификатор конечного узла.</param>
    /// <returns>Добавленная дуга со ссылкой на переданную модель.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="model"/> равна <see langword="null"/>.</exception>
    /// <exception cref="KeyNotFoundException">В графе отсутствует начальный или конечный узел.</exception>
    /// <exception cref="ArgumentException">Дуга с указанным идентификатором уже есть в графе.</exception>
    public Arc AddArc(IArcModel model, long startNodeId, long endNodeId)
    {
        Guard.IsNotNull(model);
        return AddArc(new Arc(model, GetNode(startNodeId), GetNode(endNodeId)));
    }

    private Arc AddArc(Arc arc)
    {
        _arcs.Add(arc);
        return arc;
    }

    /// <summary>Возвращает узел по идентификатору <see cref="Node.Id"/>.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <returns>Узел с указанным идентификатором.</returns>
    /// <exception cref="KeyNotFoundException">В графе нет узла с указанным идентификатором.</exception>
    public Node GetNode(long id) => _nodes[id];

    /// <summary>Возвращает дугу по идентификатору <see cref="Arc.Id"/>.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <returns>Дуга с указанным идентификатором.</returns>
    /// <exception cref="KeyNotFoundException">В графе нет дуги с указанным идентификатором.</exception>
    public Arc GetArc(long id) => _arcs[id];

    /// <summary>Ищет узел по идентификатору <see cref="Node.Id"/>.</summary>
    /// <param name="id">Идентификатор узла.</param>
    /// <param name="node">Найденный узел или <see langword="null"/>, если узел отсутствует.</param>
    /// <returns><see langword="true"/> если узел найден, иначе <see langword="false"/>.</returns>
    public bool TryGetNode(long id, [NotNullWhen(true)] out Node? node) =>
        _nodes.TryGetValue(id, out node);

    /// <summary>Ищет дугу по идентификатору <see cref="Arc.Id"/>.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="arc">Найденная дуга или <see langword="null"/>, если дуга отсутствует.</param>
    /// <returns><see langword="true"/> если дуга найдена, иначе <see langword="false"/>.</returns>
    public bool TryGetArc(long id, [NotNullWhen(true)] out Arc? arc) =>
        _arcs.TryGetValue(id, out arc);

    /// <summary>Возвращает дуги, у которых <see cref="Arc.End"/> соответствует указанному узлу.</summary>
    /// <param name="nodeId">Идентификатор конечного узла.</param>
    /// <returns>Последовательность дуг в порядке добавления. Отбор выполняется при перечислении.</returns>
    /// <exception cref="KeyNotFoundException">В графе нет узла с указанным идентификатором.</exception>
    public IEnumerable<Arc> GetIncomingArcs(long nodeId)
    {
        var node = GetNode(nodeId);
        return _arcs.Where(arc => arc.End == node);
    }

    /// <summary>Возвращает дуги, у которых <see cref="Arc.Start"/> соответствует указанному узлу.</summary>
    /// <param name="nodeId">Идентификатор начального узла.</param>
    /// <returns>Последовательность дуг в порядке добавления. Отбор выполняется при перечислении.</returns>
    /// <exception cref="KeyNotFoundException">В графе нет узла с указанным идентификатором.</exception>
    public IEnumerable<Arc> GetOutgoingArcs(long nodeId)
    {
        var node = GetNode(nodeId);
        return _arcs.Where(arc => arc.Start == node);
    }

    /// <summary>Удаляет дугу по идентификатору <see cref="Arc.Id"/>.</summary>
    /// <param name="id">Идентификатор удаляемой дуги.</param>
    /// <returns><see langword="true"/> если дуга удалена, иначе <see langword="false"/>.</returns>
    /// <remarks>Удаление занимает линейное время по числу дуг в <see cref="Arcs"/>.</remarks>
    public bool RemoveArc(long id) => _arcs.Remove(id);

    /// <summary>Удаляет узел и все его входящие и исходящие дуги.</summary>
    /// <param name="id">Идентификатор удаляемого узла.</param>
    /// <returns><see langword="true"/> если узел удалён, иначе <see langword="false"/>.</returns>
    /// <remarks>
    /// Поиск связанных дуг занимает линейное время по числу дуг в <see cref="Arcs"/>.
    /// Каждая найденная дуга удаляется за линейное время по числу оставшихся дуг.
    /// Удаление самого узла занимает линейное время по числу узлов в <see cref="Nodes"/>.
    /// </remarks>
    public bool RemoveNode(long id)
    {
        if (!TryGetNode(id, out var node))
            return false;

        foreach (var arc in _arcs.Where(arc => arc.Start == node || arc.End == node).ToArray())
            _arcs.Remove(arc.Id);

        return _nodes.Remove(id);
    }

    private sealed class KeyedItems<T>(Func<T, long> getId) : KeyedCollection<long, T>
    {
        protected override long GetKeyForItem(T item) => getId(item);
    }
}
