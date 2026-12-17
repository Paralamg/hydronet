using CommunityToolkit.Diagnostics;

namespace HydroNet.Solvers;

/// <summary>Допуски совместного стационарного расчёта <see cref="StaticSolver"/>.</summary>
public sealed class StaticOptions
{
    /// <summary>Параметры МГГ и проверки невязок после переноса.</summary>
    public HydraulicOptions Hydraulic { get; init; } = new();

    /// <summary>
    /// Порог <see cref="TransportOptions.ZeroFlow"/> от нуля до <see cref="HydraulicOptions.FlowRateAccuracy"/> включительно.
    /// При совместном расчёте <see cref="TransportOptions.BalanceTolerance"/> заменяется гидравлическим допуском в кг/с.
    /// </summary>
    public TransportOptions Transport { get; init; } = new();

    /// <summary>Максимальное число пар расчётов гидравлики и переноса.</summary>
    public int MaxIterations { get; init; } = 50;

    /// <summary>Допуск максимального изменения абсолютного давления, Па.</summary>
    public double PressureAccuracy { get; init; } = 1;

    /// <summary>Допуск изменения массового расхода, кг/с, не меньше <see cref="HydraulicOptions.FlowRateAccuracy"/>.</summary>
    public double MassFlowAccuracy { get; init; } = 0.001;

    /// <summary>Допуск максимального изменения температуры, К.</summary>
    public double TemperatureAccuracy { get; init; } = 0.001;

    /// <summary>Допуск максимального абсолютного изменения массовой доли любой партии.</summary>
    public double FractionAccuracy { get; init; } = 1e-6;

    internal void Validate()
    {
        Guard.IsNotNull(Hydraulic);
        Guard.IsNotNull(Transport);
        HydraulicSolver.ValidateOptions(Hydraulic);
        Guard.IsGreaterThan(MaxIterations, 0);
        Guard.IsTrue(double.IsFinite(PressureAccuracy) && PressureAccuracy > 0, nameof(PressureAccuracy));
        Guard.IsTrue(double.IsFinite(MassFlowAccuracy) && MassFlowAccuracy >= Hydraulic.FlowRateAccuracy,
            nameof(MassFlowAccuracy));
        Guard.IsTrue(double.IsFinite(TemperatureAccuracy) && TemperatureAccuracy > 0, nameof(TemperatureAccuracy));
        Guard.IsTrue(double.IsFinite(FractionAccuracy) && FractionAccuracy > 0, nameof(FractionAccuracy));
        Guard.IsTrue(Transport.ZeroFlow >= 0 && Transport.ZeroFlow <= Hydraulic.FlowRateAccuracy, nameof(Transport.ZeroFlow));
        Guard.IsTrue(double.IsFinite(Transport.BalanceTolerance) && Transport.BalanceTolerance > 0,
            nameof(Transport.BalanceTolerance));
    }
}
