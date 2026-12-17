using HydroNet.Abstractions.Models;

namespace HydroNet.Network;

/// <summary>Узел ориентированного графа <see cref="Graph"/>.</summary>
public sealed class Node(long id)
{
    /// <summary>Идентификатор узла в графе.</summary>
    public long Id { get; } = id;

    /// <summary>Расчётная модель узла или <see langword="null"/> для узла без модели.</summary>
    public INodeModel? Model { get; }

    internal Node(INodeModel model) : this(model.Id)
    {
        Model = model;
    }
}
