namespace HydroNet.Network;

/// <summary>Узел ориентированного графа <see cref="Graph"/>.</summary>
public sealed class Node(long id)
{
    /// <summary>Идентификатор узла в графе.</summary>
    public long Id { get; } = id;
}
