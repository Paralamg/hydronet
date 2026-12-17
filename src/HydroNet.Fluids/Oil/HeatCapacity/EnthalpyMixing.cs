using CommunityToolkit.Diagnostics;
using HydroNet.Fluids.Oil.Abstractions;

namespace HydroNet.Fluids.Oil.HeatCapacity;

/// <summary>Интегрирует теплоёмкость, усреднённую по массовым долям партий нефти.</summary>
/// <remarks>Каждое преобразование занимает O(n) времени и O(1) дополнительной памяти для n партий.</remarks>
public sealed class EnthalpyMixing : ITemperatureMixingModel
{
    private const double ReferenceTemperature = 293.15;
    private readonly IOilHeatCapacityModel _heatCapacity;

    /// <summary>Использует модель теплоёмкости <see cref="OilHeatCapacity"/>.</summary>
    public EnthalpyMixing() : this(new OilHeatCapacity()) { }

    /// <summary>Задаёт модель теплоёмкости для всех партий смеси.</summary>
    /// <param name="heatCapacity">Модель линейной зависимости теплоёмкости от температуры.</param>
    public EnthalpyMixing(IOilHeatCapacityModel heatCapacity)
    {
        Guard.IsNotNull(heatCapacity);
        _heatCapacity = heatCapacity;
    }

    /// <inheritdoc />
    public double SpecificEnthalpy(OilMixture mix, double t)
        => SpecificEnthalpy(MixtureCoefficients(mix), t);

    internal static double SpecificEnthalpy((double C0, double B) coefficients, double t)
    {
        Capacity(coefficients, t);
        var (c0, b) = coefficients;
        var delta = t - ReferenceTemperature;
        var h = delta * (c0 + 0.5 * b * delta);
        Guard.IsTrue(double.IsFinite(h), nameof(t));
        return h;
    }

    internal static double Capacity((double C0, double B) coefficients, double t)
    {
        Guard.IsTrue(double.IsFinite(t) && t > 0, nameof(t));
        var capacity = coefficients.C0 + coefficients.B * (t - ReferenceTemperature);
        Guard.IsTrue(double.IsFinite(capacity) && capacity > 0, nameof(t),
            "При заданной температуре теплоёмкость смеси должна быть положительной.");
        return capacity;
    }

    /// <inheritdoc />
    public double Temperature(OilMixture mix, double h)
    {
        Guard.IsTrue(double.IsFinite(h), nameof(h));
        var (c0, b) = MixtureCoefficients(mix);
        double delta;
        if (b == 0)
            delta = h / c0;
        else
        {
            // Корень дискриминанта равен c(T). Рационализация исключает вычитание близких чисел.
            var discriminant = c0 * c0 + 2 * b * h;
            Guard.IsTrue(double.IsFinite(discriminant) && discriminant > 0, nameof(h),
                "Нет решения с положительной теплоёмкостью.");
            delta = 2 * h / (c0 + Math.Sqrt(discriminant));
        }

        var t = ReferenceTemperature + delta;
        Guard.IsTrue(double.IsFinite(t) && t > 0, nameof(h),
            "Энтальпии должна соответствовать положительная абсолютная температура.");
        return t;
    }

    internal (double C0, double B) MixtureCoefficients(OilMixture mix)
    {
        Guard.IsNotNull(mix);
        double a = 0, b = 0;
        foreach (var (id, fraction) in mix.Fractions)
        {
            var (ai, bi) = _heatCapacity.Coefficients(mix.Passports[id]);
            a += fraction * ai;
            b += fraction * bi;
        }

        var c0 = a + b * ReferenceTemperature;
        Guard.IsTrue(double.IsFinite(c0) && c0 > 0, nameof(mix),
            "При опорной температуре теплоёмкость смеси должна быть положительной.");
        return (c0, b);
    }
}
