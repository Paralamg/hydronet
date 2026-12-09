namespace HydroNet.Network;

/// <summary>Дуга ориентированного графа, соединяющая два узла <see cref="Node"/>.</summary>
public sealed class Arc(long id, Node start, Node end)
{
    /// <summary>Идентификатор дуги в графе.</summary>
    public long Id { get; } = id;

    /// <summary>Начальный узел дуги.</summary>
    public Node Start { get; } = start;

    /// <summary>Конечный узел дуги.</summary>
    public Node End { get; } = end;
}
