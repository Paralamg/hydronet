using CommunityToolkit.Diagnostics;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.Density;
using HydroNet.Fluids.Oil.Viscosity;

namespace HydroNet.Fluids.Oil.Mixing;

/// <summary>Складывает удельные объёмы и усредняет кубические корни вязкостей по объёмным долям.</summary>
/// <remarks>Время и дополнительная память пропорциональны числу партий в смеси.</remarks>
public sealed class OilMixing : IOilMixingModel
{
    private readonly IOilDensityModel _density;
    private readonly IOilViscosityModel _viscosity;

    /// <summary>Использует <see cref="LinearDensity"/> и <see cref="ViscosityCurve"/>.</summary>
    public OilMixing() : this(new LinearDensity(), new ViscosityCurve()) { }

    /// <summary>Задаёт модели рабочих свойств отдельных партий нефти.</summary>
    /// <param name="density">Модель плотности.</param>
    /// <param name="viscosity">Модель кинематической вязкости.</param>
    public OilMixing(IOilDensityModel density, IOilViscosityModel viscosity)
    {
        Guard.IsNotNull(density);
        Guard.IsNotNull(viscosity);
        _density = density;
        _viscosity = viscosity;
    }

    /// <inheritdoc />
    public (double Value, double Dp) Evaluate(OilMixture mix, double p, double t, bool viscosity)
    {
        var volumes = CalculateVolumes(mix, p, t);
        return viscosity ? CalculateViscosity(volumes, p, t) : volumes.Density;
    }

    internal readonly record struct Volumes(
        (OilPassport Oil, double Value, double Dp)[] Parts,
        (double Value, double Dp) Density);

    internal Volumes CalculateVolumes(OilMixture mix, double p, double t)
    {
        Guard.IsNotNull(mix);
        Guard.IsTrue(double.IsFinite(p) && p > 0, nameof(p));
        Guard.IsTrue(double.IsFinite(t) && t > 0, nameof(t));

        var parts = new (OilPassport, double, double)[mix.Components.Length];
        var index = 0;
        double total = 0, totalDp = 0;
        foreach (var (oil, weight) in mix.Components)
        {
            var (density, dp) = EvaluateDensity(oil, p, t);
            var volume = weight / density;
            var volumeDp = -volume * (dp / density);
            parts[index++] = (oil, volume, volumeDp);
            // У чистой нефти обратный пересчёт из удельного объёма может сдвинуть
            // рабочий расход на один шаг double и переключить характеристику насоса.
            if (parts.Length == 1 && weight == 1)
                return new Volumes(parts, (density, dp));

            total += volume;
            totalDp += volumeDp;
        }

        var rho = 1 / total;
        var rhoDp = -totalDp * rho * rho;
        Guard.IsTrue(double.IsFinite(rho) && rho > 0 && double.IsFinite(rhoDp), nameof(mix));
        return new Volumes(parts, (rho, rhoDp));
    }

    /// <summary>Плотность партии, кг/м³, и её производная по давлению; для чистой нефти это свойство смеси.</summary>
    internal (double Value, double Dp) EvaluateDensity(OilPassport oil, double p, double t)
    {
        var (density, dp) = _density.Evaluate(oil, p, t);
        Guard.IsTrue(double.IsFinite(density) && density > 0 && double.IsFinite(dp), nameof(oil));
        return (density, dp);
    }

    /// <summary>Вязкость партии, м²/с, и её производная по давлению; для чистой нефти это свойство смеси.</summary>
    internal (double Value, double Dp) EvaluateViscosity(OilPassport oil, double p, double t)
    {
        var (nu, dp) = _viscosity.Evaluate(oil, p, t);
        Guard.IsTrue(double.IsFinite(nu) && nu > 0 && double.IsFinite(dp), nameof(oil));
        return (nu, dp);
    }

    internal (double Value, double Dp) CalculateViscosity(Volumes volumes, double p, double t)
    {
        var (rho, rhoDp) = volumes.Density;
        double mean = 0, meanDp = 0;
        foreach (var (oil, volume, volumeDp) in volumes.Parts)
        {
            var (nu, nuDp) = EvaluateViscosity(oil, p, t);
            if (volumes.Parts.Length == 1)
                return (nu, nuDp);

            // φᵢ = (wᵢ/ρᵢ)ρ. При разных модулях упругости её производная не равна нулю.
            var fraction = volume * rho;
            var fractionDp = volumeDp * rho + volume * rhoDp;
            var root = Math.Cbrt(nu);
            mean += fraction * root;
            meanDp += fractionDp * root + fraction * nuDp / (3 * root * root);
        }

        var value = mean * mean * mean;
        var dp = 3 * mean * mean * meanDp;
        Guard.IsTrue(double.IsFinite(value) && value > 0 && double.IsFinite(dp), nameof(volumes));
        return (value, dp);
    }
}
