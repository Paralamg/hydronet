using HydroNet.Abstractions.Fluids;

namespace HydroNet.Abstractions.Models;

/// <summary>Состояние узла или геометрического конца дуги.</summary>
/// <param name="Pressure">Абсолютное давление, Па. Ноль допустим до инициализации.</param>
/// <param name="MassFlowRate">Массовый расход, кг/с. Положителен при подаче в сеть или от начала дуги к концу.</param>
/// <param name="Temperature">Температура, К. Ноль означает отсутствие данных до заполнения.</param>
/// <param name="Mixture">Массовый состав среды. До заполнения может отсутствовать.</param>
/// <remarks>
/// При передаче другому владельцу используйте <see cref="Copy"/> или <see cref="Bind"/>.
/// Равенство учитывает только данные, без привязки и кеша.
/// </remarks>
public readonly record struct Flow(double Pressure, double MassFlowRate, double Temperature = 0, IFluidMixture? Mixture = null)
{
    private readonly Context? _context;

    /// <summary>Абсолютное давление, Па.</summary>
    public double Pressure
    {
        get;
        init { field = value; _context = _context?.Copy(); }
    } = Pressure;

    /// <summary>Температура, К.</summary>
    public double Temperature
    {
        get;
        init { field = value; _context = _context?.Copy(); }
    } = Temperature;

    /// <summary>Неизменяемый массовый состав.</summary>
    public IFluidMixture? Mixture
    {
        get;
        init { field = value; _context = _context?.Copy(); }
    } = Mixture;

    private Flow(Flow data, IFluidPropertiesModel model)
        : this(data.Pressure, data.MassFlowRate, data.Temperature, data.Mixture) => _context = new Context(model);

    /// <summary>Свойства среды при собственном давлении. Для первого доступа требуется <see cref="Bind"/>.</summary>
    public IFluidState State => StateAt(Pressure);

    /// <summary>Модель для проверки каталога смесей без вычисления свойств. До <see cref="Bind"/> отсутствует.</summary>
    public IFluidPropertiesModel? PropertiesModel => _context?.Model;

    /// <summary>Создаёт независимую привязку к модели свойств без вычисления самих свойств.</summary>
    /// <param name="model">Модель среды сети.</param>
    public Flow Bind(IFluidPropertiesModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new Flow(this, model);
    }

    /// <summary>Копирует данные и привязку без кеша свойств за O(1), в том числе для снимка и отката.</summary>
    public Flow Copy() => _context is null ? this : new Flow(this, _context.Model);

    /// <summary>Свойства при том же составе и температуре для заданного давления.</summary>
    /// <param name="pressure">Абсолютное давление, Па.</param>
    /// <remarks>При отличии давления от <see cref="Pressure"/> создаёт отдельное состояние секции.</remarks>
    public IFluidState StateAt(double pressure)
    {
        if (_context is null || Mixture is null)
            throw new InvalidOperationException("Для расчёта свойств требуются состав и привязка к модели среды.");

        if (pressure != Pressure)
            return _context.Model.CreateState(Mixture, pressure, Temperature);

        return _context.State ??= _context.Model.CreateState(Mixture, pressure, Temperature);
    }

    /// <inheritdoc/>
    public bool Equals(Flow other) => Pressure.Equals(other.Pressure) && MassFlowRate.Equals(other.MassFlowRate)
        && Temperature.Equals(other.Temperature) && Equals(Mixture, other.Mixture);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Pressure, MassFlowRate, Temperature, Mixture);

    /// <inheritdoc/>
    public override string ToString() => $"p = {Pressure} Па, G = {MassFlowRate} кг/с, T = {Temperature} К";

    private sealed class Context(IFluidPropertiesModel model)
    {
        public IFluidPropertiesModel Model => model;
        public IFluidState? State { get; set; }
        public Context Copy() => new(model);
    }
}
