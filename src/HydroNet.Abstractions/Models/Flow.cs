using HydroNet.Abstractions.Fluids;

namespace HydroNet.Abstractions.Models;

/// <summary>Состояние узла или геометрического конца дуги.</summary>
/// <param name="Pressure">Абсолютное давление, Па. Ноль допустим до инициализации.</param>
/// <param name="MassFlowRate">Массовый расход, кг/с. Положителен при подаче в сеть или от начала дуги к концу.</param>
/// <param name="Temperature">Температура, К. Ноль означает отсутствие данных до заполнения.</param>
/// <param name="Mixture">Неизменяемый массовый состав среды. До заполнения может отсутствовать.</param>
/// <remarks>
/// Неизменяемое значение: копирование и <see langword="with"/> сохраняют привязку <see cref="Bind"/> и не выделяют
/// память. Равенство учитывает только данные, без привязки.
/// </remarks>
public readonly record struct Flow(double Pressure, double MassFlowRate, double Temperature = 0, IFluidMixture? Mixture = null)
{
    private Flow(Flow data, IFluidPropertiesModel model)
        : this(data.Pressure, data.MassFlowRate, data.Temperature, data.Mixture) => PropertiesModel = model;

    /// <summary>Свойства среды при собственном давлении. Требуется <see cref="Bind"/>.</summary>
    /// <remarks>
    /// Каждое обращение создаёт новое состояние и вычисляет его свойства заново. Если нужно несколько свойств,
    /// сохраните состояние в переменной.
    /// </remarks>
    public IFluidState State => StateAt(Pressure);

    /// <summary>Модель среды, заданная <see cref="Bind"/>, или <see langword="null"/> до привязки.</summary>
    public IFluidPropertiesModel? PropertiesModel { get; }

    /// <summary>Создаёт значение с привязкой к модели свойств без вычисления самих свойств.</summary>
    /// <param name="model">Модель среды сети.</param>
    public Flow Bind(IFluidPropertiesModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new Flow(this, model);
    }

    /// <summary>Возвращает то же значение с той же привязкой; равносильно присваиванию.</summary>
    public Flow Copy() => this;

    /// <summary>Свойства при том же составе и температуре для заданного давления.</summary>
    /// <param name="pressure">Абсолютное давление, Па.</param>
    /// <remarks>Каждый вызов создаёт новое состояние.</remarks>
    /// <exception cref="InvalidOperationException">Нет состава или привязки <see cref="Bind"/>.</exception>
    public IFluidState StateAt(double pressure)
    {
        var (model, mixture) = RequireBound();
        return model.CreateState(mixture, pressure, Temperature);
    }

    /// <summary>Плотность при том же составе и температуре для заданного давления, без вычисления вязкости.</summary>
    /// <param name="pressure">Абсолютное давление, Па.</param>
    /// <remarks>Выделение памяти зависит от <see cref="IFluidPropertiesModel.EvaluateDensity"/> модели.</remarks>
    /// <exception cref="InvalidOperationException">Нет состава или привязки <see cref="Bind"/>.</exception>
    public FluidDensity DensityAt(double pressure)
    {
        var (model, mixture) = RequireBound();
        return model.EvaluateDensity(mixture, pressure, Temperature);
    }

    /// <summary>Плотность и вязкость при том же составе и температуре для заданного давления.</summary>
    /// <param name="pressure">Абсолютное давление, Па.</param>
    /// <remarks>Выделение памяти зависит от <see cref="IFluidPropertiesModel.EvaluateProperties"/> модели.</remarks>
    /// <exception cref="InvalidOperationException">Нет состава или привязки <see cref="Bind"/>.</exception>
    public FluidProperties PropertiesAt(double pressure)
    {
        var (model, mixture) = RequireBound();
        return model.EvaluateProperties(mixture, pressure, Temperature);
    }

    /// <inheritdoc/>
    public bool Equals(Flow other) => Pressure.Equals(other.Pressure) && MassFlowRate.Equals(other.MassFlowRate)
        && Temperature.Equals(other.Temperature) && Equals(Mixture, other.Mixture);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Pressure, MassFlowRate, Temperature, Mixture);

    /// <inheritdoc/>
    public override string ToString() => $"p = {Pressure} Па, G = {MassFlowRate} кг/с, T = {Temperature} К";

    private (IFluidPropertiesModel Model, IFluidMixture Mixture) RequireBound() =>
        PropertiesModel is { } model && Mixture is { } mixture
            ? (model, mixture)
            : throw new InvalidOperationException("Для расчёта свойств требуются состав и привязка к модели среды.");
}
