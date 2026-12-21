namespace HydroNet.Solvers.Hydraulic;

/// <summary>Ограничение числа итераций и допуски расчёта <see cref="HydraulicSolver"/>.</summary>
public sealed class HydraulicOptions
{
    /// <summary>Максимальное число поправок МГГ.</summary>
    public int MaxIterations { get; init; } = 50;

    /// <summary>Допуск невязки уравнения дуги и абсолютная часть допуска поправки давления, Па.</summary>
    public double PressureAccuracy { get; init; } = 1e-3;

    /// <summary>Допуск узлового дисбаланса и абсолютная часть допуска поправки массового расхода, кг/с.</summary>
    public double FlowRateAccuracy { get; init; } = 1e-8;

    /// <summary>
    /// Относительный допуск поправок. К абсолютному допуску прибавляется эта доля модуля
    /// текущего давления или расхода. Ноль оставляет только абсолютные допуски.
    /// </summary>
    public double RelativeAccuracy { get; init; } = 1e-9;
}
