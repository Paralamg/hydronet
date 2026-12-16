namespace HydroNet.Abstractions.Models;

/// <summary>Общий контракт для <see cref="INodeModel"/> и <see cref="IArcModel"/>.</summary>
public interface IComputationalModel
{
    /// <summary>Идентификатор узла или дуги, к которым привязана модель.</summary>
    long Id { get; }
}
