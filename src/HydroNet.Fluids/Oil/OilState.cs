using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.HeatCapacity;
using HydroNet.Fluids.Oil.Mixing;

namespace HydroNet.Fluids.Oil;

/// <summary>Ленивое состояние смеси нефти, создаваемое через <see cref="OilPropertiesModel.CreateState"/>.</summary>
/// <remarks>
/// Состояние предназначено для одного владельца. При штатных стратегиях первое обращение к свойству
/// требует до O(n) времени и памяти для n партий, повторные обращения занимают O(1).
/// </remarks>
public sealed class OilState : IFluidState
{
    private readonly OilMixture _mix;
    private readonly double _p;
    private readonly double _t;
    private readonly IOilMixingModel _mixing;
    private readonly EnthalpyMixing _heat;
    private readonly ITemperatureMixingModel _temperature;

    private OilMixing.Volumes? _volumes;
    private (double Value, double Dp)? _density;
    private (double Value, double Dp)? _viscosity;
    private (double C0, double B)? _coefficients;
    private double? _dynamicViscosity;
    private double? _capacity;
    private double? _enthalpy;
    private double? _standardDensity;

    internal OilState(OilMixture mix, double p, double t, IOilMixingModel mixing,
        EnthalpyMixing heat, ITemperatureMixingModel temperature)
    {
        _mix = mix;
        _p = p;
        _t = t;
        _mixing = mixing;
        _heat = heat;
        _temperature = temperature;
    }

    /// <inheritdoc />
    public double Density => DensityResult.Value;

    /// <inheritdoc />
    public double DensityPressureDerivative => DensityResult.Dp;

    /// <inheritdoc />
    public double KinematicViscosity => ViscosityResult.Value;

    /// <inheritdoc />
    public double KinematicViscosityPressureDerivative => ViscosityResult.Dp;

    /// <inheritdoc />
    public double DynamicViscosity => _dynamicViscosity ??= CalculateDynamicViscosity();

    /// <summary>Удельная теплоёмкость смеси c = Σ wᵢcᵢ(T) по модели теплоёмкости партий, Дж/(кг·К).</summary>
    /// <remarks>
    /// Значение всегда вычисляется по <see cref="IOilHeatCapacityModel"/>, переданной в
    /// <see cref="OilPropertiesModel"/>, даже если задана пользовательская <see cref="ITemperatureMixingModel"/>.
    /// Контракт <see cref="ITemperatureMixingModel"/> не содержит теплоёмкости, поэтому при несогласованных
    /// моделях это значение может отличаться от производной ∂h/∂T пользовательской модели.
    /// </remarks>
    public double HeatCapacity => _capacity ??= EnthalpyMixing.Capacity(Coefficients, _t);

    /// <inheritdoc />
    public double SpecificEnthalpy => _enthalpy ??= ReferenceEquals(_heat, _temperature)
        ? EnthalpyMixing.SpecificEnthalpy(Coefficients, _t)
        : _temperature.SpecificEnthalpy(_mix, _t);

    /// <inheritdoc />
    public double StandardDensity => _standardDensity ??=
        _p == StandardConditions.Pressure && _t == StandardConditions.Temperature
        ? Density
        : _mixing.Evaluate(_mix, StandardConditions.Pressure, StandardConditions.Temperature, false).Value;

    private (double C0, double B) Coefficients => _coefficients ??= _heat.MixtureCoefficients(_mix);

    private (double Value, double Dp) DensityResult => _density ??= Evaluate(false);

    private (double Value, double Dp) ViscosityResult => _viscosity ??= Evaluate(true);

    private double CalculateDynamicViscosity()
    {
        var mu = Density * KinematicViscosity;
        Guard.IsTrue(double.IsFinite(mu) && mu > 0, nameof(KinematicViscosity),
            "Получена недопустимая динамическая вязкость.");
        return mu;
    }

    private (double Value, double Dp) Evaluate(bool viscosity)
    {
        if (_mixing is not OilMixing mixing)
            return _mixing.Evaluate(_mix, _p, _t, viscosity);

        var volumes = _volumes ??= mixing.CalculateVolumes(_mix, _p, _t);
        return viscosity ? mixing.CalculateViscosity(volumes, _p, _t) : volumes.Density;
    }
}
