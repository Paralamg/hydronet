namespace HydroNet.Solvers;

/// <summary>Ограничение числа итераций и допуски стационарного расчёта.</summary>
public sealed class StaticOptions
{
    /// <summary>Максимальное число поправок МГГ.</summary>
    public int MaxIterations { get; init; } = 50;

    /// <summary>Допустимый модуль невязки уравнения дуги, Па.</summary>
    public double PressureAccuracy { get; init; } = 1e-3;

    /// <summary>Допустимый модуль узлового дисбаланса приведённого расхода, м³/с.</summary>
    public double FlowRateAccuracy { get; init; } = 1e-8;
}
