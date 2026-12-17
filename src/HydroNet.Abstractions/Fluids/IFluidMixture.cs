namespace HydroNet.Abstractions.Fluids;

/// <summary>Неизменяемый массовый состав смеси.</summary>
public interface IFluidMixture
{
    /// <summary>
    /// Ненулевые безразмерные массовые доли по стабильным идентификаторам компонентов.
    /// </summary>
    IReadOnlyDictionary<long, double> Fractions { get; }
}
