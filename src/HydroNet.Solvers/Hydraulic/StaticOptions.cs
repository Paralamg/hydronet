using CommunityToolkit.Diagnostics;

namespace HydroNet.Solvers.Hydraulic;

/// <summary>Допуски совместного стационарного расчёта <see cref="StaticSolver"/>.</summary>
public sealed class StaticOptions
{
    /// <summary>Параметры МГГ и проверки невязок после переноса.</summary>
    public HydraulicOptions Hydraulic { get; init; } = new();

    /// <summary>
    /// Порог активности расходов при переносе. По умолчанию <see langword="null"/>: порог
    /// <see cref="TransportOptions.ZeroFlow"/> равен <see cref="HydraulicOptions.FlowRateAccuracy"/>, кг/с,
    /// чтобы остаточный численный расход МГГ в тупиковых ветвях не считался движением среды.
    /// </summary>
    /// <remarks>
    /// Явно заданный <see cref="TransportOptions.ZeroFlow"/> должен лежать в диапазоне от нуля до
    /// <see cref="HydraulicOptions.FlowRateAccuracy"/> включительно, кг/с. Нулевой порог считает активной
    /// любую дугу с ненулевым расходом, включая численный шум МГГ.
    /// Значение <see cref="TransportOptions.BalanceTolerance"/> при совместном расчёте не используется и не
    /// проверяется: допуск узлового баланса и исключённого проходящего расхода всегда равен
    /// <see cref="HydraulicOptions.FlowRateAccuracy"/>, кг/с.
    /// </remarks>
    public TransportOptions? Transport { get; init; }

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
        HydraulicSolver.ValidateOptions(Hydraulic);
        Guard.IsGreaterThan(MaxIterations, 0);
        Guard.IsTrue(double.IsFinite(PressureAccuracy) && PressureAccuracy > 0, nameof(PressureAccuracy));
        Guard.IsTrue(double.IsFinite(MassFlowAccuracy) && MassFlowAccuracy >= Hydraulic.FlowRateAccuracy,
            nameof(MassFlowAccuracy));
        Guard.IsTrue(double.IsFinite(TemperatureAccuracy) && TemperatureAccuracy > 0, nameof(TemperatureAccuracy));
        Guard.IsTrue(double.IsFinite(FractionAccuracy) && FractionAccuracy > 0, nameof(FractionAccuracy));
        if (Transport is not null)
            Guard.IsTrue(Transport.ZeroFlow >= 0 && Transport.ZeroFlow <= Hydraulic.FlowRateAccuracy,
                nameof(TransportOptions.ZeroFlow));
    }

    /// <summary>Параметры переноса внутри совместной итерации с порогом и допуском в кг/с.</summary>
    internal TransportOptions GetCoupledTransport()
    {
        double accuracy = Hydraulic.FlowRateAccuracy;
        return new TransportOptions(Transport?.ZeroFlow ?? accuracy, accuracy);
    }
}
