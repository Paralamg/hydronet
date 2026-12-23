namespace HydroNet.Abstractions.Fluids;

/// <summary>Связывает состав среды с её рабочими и тепловыми свойствами.</summary>
public interface IFluidPropertiesModel
{
    /// <summary>Допускает одновременные вызовы модели на разных трубах с общими неизменяемыми смесями.</summary>
    bool SupportsConcurrentEvaluation => false;

    /// <summary>
    /// Разрешает повторно использовать удельную энтальпию, Дж/кг, при неизменных составе, температуре
    /// и <see cref="StandardConditions.Pressure"/> в течение срока жизни модели.
    /// </summary>
    bool CanCacheSpecificEnthalpy => false;

    /// <summary>Проверяет соответствие компонентов смеси каталогу модели до объединения массовых долей.</summary>
    /// <param name="mixture">Проверяемая смесь.</param>
    /// <exception cref="ArgumentException">Смесь несовместима с моделью или её каталогом.</exception>
    void Validate(IFluidMixture mixture);

    /// <summary>Восстанавливает смесь по идентификаторам компонентов из каталога модели.</summary>
    /// <param name="fractions">Безразмерные массовые доли, в сумме равные единице.</param>
    /// <returns>Неизменяемый состав смеси.</returns>
    IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions);

    /// <summary>Создаёт независимое состояние при заданных составе, давлении и температуре.</summary>
    /// <param name="mixture">Состав среды.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <returns>Состояние с собственным кешем свойств.</returns>
    IFluidState CreateState(IFluidMixture mixture, double p, double t);

    /// <summary>Вычисляет плотность, не вычисляя вязкость.</summary>
    /// <param name="mixture">Состав среды.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <returns>Те же значения, что у состояния <see cref="CreateState"/>.</returns>
    /// <remarks>
    /// Реализация по умолчанию создаёт состояние. Решатель вызывает метод на каждой итерации для каждой задвижки и
    /// насоса, поэтому собственная реализация без выделения памяти заметно ускоряет расчёт больших сетей.
    /// </remarks>
    FluidDensity EvaluateDensity(IFluidMixture mixture, double p, double t)
    {
        var state = CreateState(mixture, p, t);
        return new FluidDensity(state.Density, state.DensityPressureDerivative);
    }

    /// <summary>Вычисляет плотность и кинематическую вязкость.</summary>
    /// <param name="mixture">Состав среды.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <returns>Те же значения, что у состояния <see cref="CreateState"/>.</returns>
    /// <remarks>Реализация по умолчанию создаёт состояние, как у <see cref="EvaluateDensity"/>.</remarks>
    FluidProperties EvaluateProperties(IFluidMixture mixture, double p, double t)
    {
        var state = CreateState(mixture, p, t);
        return new FluidProperties(new FluidDensity(state.Density, state.DensityPressureDerivative),
            state.KinematicViscosity, state.KinematicViscosityPressureDerivative);
    }

    /// <summary>Восстанавливает температуру смеси по удельной энтальпии.</summary>
    /// <param name="mixture">Состав среды.</param>
    /// <param name="h">Удельная энтальпия, Дж/кг.</param>
    /// <returns>Температура, К.</returns>
    double Temperature(IFluidMixture mixture, double h);
}
