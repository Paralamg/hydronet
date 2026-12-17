namespace HydroNet.Abstractions.Fluids;

/// <summary>Стандартные условия для <see cref="IFluidState.StandardDensity"/>.</summary>
public static class StandardConditions
{
    /// <summary>Стандартное абсолютное давление, Па.</summary>
    public const double Pressure = 101_325;

    /// <summary>Стандартная температура, К.</summary>
    public const double Temperature = 293.15;
}
