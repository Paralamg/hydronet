using System.Collections.Frozen;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil.Abstractions;
using HydroNet.Fluids.Oil.HeatCapacity;
using HydroNet.Fluids.Oil.Mixing;

namespace HydroNet.Fluids.Oil;

/// <summary>Модель свойств нефти с неизменяемым каталогом паспортов партий.</summary>
/// <remarks>
/// Создание каталога требует O(n) памяти для n партий. Проверка смеси, построение состояния
/// и восстановление температуры занимают O(k) времени для k партий в смеси со штатными стратегиями.
/// </remarks>
public sealed class OilPropertiesModel : IFluidPropertiesModel
{
    private readonly FrozenDictionary<long, OilPassport> _catalog;
    private readonly IOilMixingModel _mixing;
    private readonly EnthalpyMixing _heat;
    private readonly ITemperatureMixingModel _temperature;

    /// <summary>Использует <see cref="OilMixing"/>, <see cref="OilHeatCapacity"/> и <see cref="EnthalpyMixing"/>.</summary>
    /// <param name="catalog">Паспорта партий с уникальными идентификаторами.</param>
    public OilPropertiesModel(IEnumerable<OilPassport> catalog)
        : this(catalog, new OilMixing(), new OilHeatCapacity())
    {
        SupportsConcurrentEvaluation = true;
        CanCacheSpecificEnthalpy = true;
    }

    /// <inheritdoc />
    public bool SupportsConcurrentEvaluation { get; }

    /// <inheritdoc />
    public bool CanCacheSpecificEnthalpy { get; }

    /// <summary>Задаёт модели свойств партий, сохраняя правила смешения по умолчанию.</summary>
    /// <param name="catalog">Паспорта партий.</param>
    /// <param name="density">Модель плотности партии.</param>
    /// <param name="viscosity">Модель кинематической вязкости партии.</param>
    /// <param name="heatCapacity">Модель удельной теплоёмкости партии.</param>
    public OilPropertiesModel(IEnumerable<OilPassport> catalog, IOilDensityModel density,
        IOilViscosityModel viscosity, IOilHeatCapacityModel heatCapacity)
        : this(catalog, new OilMixing(density, viscosity), heatCapacity) { }

    /// <summary>Задаёт неизменяемые стратегии расчёта свойств смеси.</summary>
    /// <param name="catalog">Паспорта партий. Для одного идентификатора допускаются только равные паспорта.</param>
    /// <param name="mixing">Правила смешения для плотности и вязкости.</param>
    /// <param name="heatCapacity">Модель удельной теплоёмкости партии.</param>
    /// <param name="temperature">
    /// Модель энтальпии и температуры. По умолчанию интегрирует заданную теплоёмкость.
    /// Пользовательская модель не влияет на <see cref="OilState.HeatCapacity"/>, которая всегда вычисляется
    /// по <paramref name="heatCapacity"/>, поэтому модели должны быть согласованы.
    /// </param>
    public OilPropertiesModel(IEnumerable<OilPassport> catalog, IOilMixingModel mixing,
        IOilHeatCapacityModel heatCapacity, ITemperatureMixingModel? temperature = null)
    {
        Guard.IsNotNull(catalog);
        Guard.IsNotNull(mixing);
        Guard.IsNotNull(heatCapacity);
        var passports = new Dictionary<long, OilPassport>();
        foreach (var oil in catalog)
        {
            Guard.IsNotNull(oil);
            if (!passports.TryAdd(oil.Id, oil))
                Guard.IsTrue(passports[oil.Id] == oil, nameof(catalog),
                    $"Для партии {oil.Id} переданы разные паспорта.");
        }

        _catalog = passports.ToFrozenDictionary();
        _mixing = mixing;
        _heat = new EnthalpyMixing(heatCapacity);
        _temperature = temperature ?? _heat;
    }

    /// <inheritdoc />
    public void Validate(IFluidMixture mixture)
    {
        Guard.IsNotNull(mixture);
        if (mixture is not OilMixture oil)
            throw new ArgumentException("Ожидалась смесь партий нефти.", nameof(mixture));

        foreach (var (passport, _) in oil.Components)
        {
            if (Lookup(passport.Id) != passport)
                throw new ArgumentException($"Паспорт партии {passport.Id} расходится с каталогом.", nameof(mixture));
        }
    }

    /// <inheritdoc />
    /// <remarks>Время и дополнительная память пропорциональны числу переданных долей.</remarks>
    public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions)
    {
        Guard.IsNotNull(fractions);
        return new OilMixture(fractions.Select(pair => (Lookup(pair.Key), pair.Value)));
    }

    /// <inheritdoc />
    public IFluidState CreateState(IFluidMixture mixture, double p, double t)
    {
        ValidateConditions(mixture, p, t);
        return new OilState((OilMixture)mixture, p, t, _mixing, _heat, _temperature);
    }

    /// <inheritdoc />
    /// <remarks>Для чистой нефти со смешением <see cref="OilMixing"/> память не выделяется.</remarks>
    public FluidDensity EvaluateDensity(IFluidMixture mixture, double p, double t)
    {
        if (_mixing is OilMixing mixing && Pure(mixture) is { } oil)
        {
            ValidateConditions(mixture, p, t);
            var (density, dp) = mixing.EvaluateDensity(oil, p, t);
            return new FluidDensity(density, dp);
        }

        var state = CreateState(mixture, p, t);
        return new FluidDensity(state.Density, state.DensityPressureDerivative);
    }

    /// <inheritdoc />
    /// <remarks>Для чистой нефти со смешением <see cref="OilMixing"/> память не выделяется.</remarks>
    public FluidProperties EvaluateProperties(IFluidMixture mixture, double p, double t)
    {
        if (_mixing is OilMixing mixing && Pure(mixture) is { } oil)
        {
            ValidateConditions(mixture, p, t);
            var (density, densityDp) = mixing.EvaluateDensity(oil, p, t);
            var (viscosity, viscosityDp) = mixing.EvaluateViscosity(oil, p, t);
            return new FluidProperties(new FluidDensity(density, densityDp), viscosity, viscosityDp);
        }

        var state = CreateState(mixture, p, t);
        return new FluidProperties(new FluidDensity(state.Density, state.DensityPressureDerivative),
            state.KinematicViscosity, state.KinematicViscosityPressureDerivative);
    }

    // A single component with a rounded weight goes through the mixing formula, as OilMixing does.
    private static OilPassport? Pure(IFluidMixture mixture) =>
        mixture is OilMixture { Components: [{ Weight: 1 } single] } ? single.Oil : null;

    private void ValidateConditions(IFluidMixture mixture, double p, double t)
    {
        Validate(mixture);
        Guard.IsTrue(double.IsFinite(p) && p > 0, nameof(p));
        Guard.IsTrue(double.IsFinite(t) && t > 0, nameof(t));
    }

    /// <inheritdoc />
    public double Temperature(IFluidMixture mixture, double h)
    {
        Validate(mixture);
        Guard.IsTrue(double.IsFinite(h), nameof(h));
        return _temperature.Temperature((OilMixture)mixture, h);
    }

    private OilPassport Lookup(long id)
    {
        if (!_catalog.TryGetValue(id, out var passport))
            throw new ArgumentException($"В каталоге отсутствует партия {id}.");
        return passport;
    }
}
