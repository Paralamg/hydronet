namespace HydroNet.Abstractions.Solvers;

/// <summary>Замыкания концов волновой дуги на шаг по времени: инварианты характеристик и линейные сопротивления.</summary>
/// <param name="InletInvariant">
/// Инвариант C⁻₀ на входе, Па: давление узла A′, к которому ведёт входная арка A → A′.
/// </param>
/// <param name="InletResistance">Сопротивление входной арки R = c₀/S, Па·с/кг.</param>
/// <param name="OutletInvariant">
/// Инвариант C⁺_N на выходе, Па: давление узла B′, от которого ведёт выходная арка B′ → B.
/// </param>
/// <param name="OutletResistance">Сопротивление выходной арки R = c_{N−1}/S, Па·с/кг.</param>
/// <remarks>
/// Законы концевых арок: p_вх − C⁻₀ = R_вх·G_вх и C⁺_N − p_вых = R_вых·G_вых, где массовые расходы G, кг/с,
/// положительны от начала дуги к концу.
/// </remarks>
public readonly record struct WaveClosures(
    double InletInvariant,
    double InletResistance,
    double OutletInvariant,
    double OutletResistance);

/// <summary>Дуга, которая на шаге по времени считается методом характеристик на двух слоях профиля.</summary>
/// <remarks>
/// Принятый слой — давления и расходы, на которых закончился последний успешный шаг. Рабочий слой заполняет
/// <see cref="PrepareStep"/>; <see cref="CompleteStep"/> дописывает в него концы и обменивает слои. Если шаг
/// сети отклонён между этими вызовами, принятый слой не изменён, а рабочий перезапишется при следующей
/// попытке. Давления абсолютные, Па; массовый расход, кг/с, положителен от начала дуги к концу.
/// </remarks>
public interface IWaveArc
{
    /// <summary>Показывает, что дуга считается волновой моделью на шаге по времени.</summary>
    bool IsWave { get; }

    /// <summary>
    /// Показывает, что свойства заморожены успешным <see cref="FreezeProperties"/> и дуга готова к шагам.
    /// </summary>
    /// <remarks>
    /// Пока значение <see langword="true"/>, откат профиля выполняют два слоя дуги, а не снимки стационарного
    /// профиля. Новый стационарный профиль или его очистка снимает заморозку.
    /// </remarks>
    bool IsFrozen { get; }

    /// <summary>
    /// Замораживает свойства среды и скорость волны по сегментам текущего профиля и делает его принятым слоем.
    /// </summary>
    /// <remarks>Повторный вызов замораживает свойства заново по текущему принятому слою.</remarks>
    /// <exception cref="InvalidOperationException">
    /// Профиль не задан, дуга не волновая или волновая модель недопустима для среды и стенки.
    /// </exception>
    void FreezeProperties();

    /// <summary>Возвращает наибольший шаг по времени, допустимый условием Куранта для принятого слоя, с.</summary>
    /// <exception cref="InvalidOperationException">Свойства не заморожены.</exception>
    double GetMaxTimeStep();

    /// <summary>
    /// Считает внутренние точки нового слоя в рабочий буфер и возвращает замыкания концов. Принятый слой не меняется.
    /// </summary>
    /// <param name="timeStep">Шаг по времени Δt, с; положительный и не больше <see cref="GetMaxTimeStep"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Шаг неконечен, неположителен или превышает допустимый.</exception>
    /// <exception cref="InvalidOperationException">
    /// Свойства не заморожены, либо в новом слое неположительное или неконечное давление или неконечный расход.
    /// </exception>
    WaveClosures PrepareStep(double timeStep);

    /// <summary>Записывает значения концов в рабочий слой и делает его принятым.</summary>
    /// <param name="inletPressure">Давление на входе, Па.</param>
    /// <param name="inletMassFlowRate">Массовый расход на входе, кг/с.</param>
    /// <param name="outletPressure">Давление на выходе, Па.</param>
    /// <param name="outletMassFlowRate">Массовый расход на выходе, кг/с.</param>
    /// <exception cref="InvalidOperationException">Шаг не подготовлен методом <see cref="PrepareStep"/>.</exception>
    void CompleteStep(double inletPressure, double inletMassFlowRate, double outletPressure, double outletMassFlowRate);
}
