using HydroNet.Abstractions.Pipes;

namespace HydroNet.Abstractions.Waves;

/// <summary>
/// Линейный закон концов волновой дуги на внутренний шаг: массовые расходы концов как функции давлений концов,
/// G_вх = <see cref="InletFlow"/> + <see cref="InletByInlet"/>·p_вх + <see cref="InletByOutlet"/>·p_вых и
/// G_вых = <see cref="OutletFlow"/> + <see cref="OutletByInlet"/>·p_вх + <see cref="OutletByOutlet"/>·p_вых.
/// </summary>
/// <param name="InletFlow">Свободный член расхода входа, кг/с.</param>
/// <param name="InletByInlet">∂G_вх/∂p_вх, кг/(с·Па).</param>
/// <param name="InletByOutlet">∂G_вх/∂p_вых, кг/(с·Па); ноль у дуги с развязанными концами.</param>
/// <param name="OutletFlow">Свободный член расхода выхода, кг/с.</param>
/// <param name="OutletByInlet">∂G_вых/∂p_вх, кг/(с·Па); ноль у дуги с развязанными концами.</param>
/// <param name="OutletByOutlet">∂G_вых/∂p_вых, кг/(с·Па).</param>
/// <remarks>
/// Закон точный на шаге: трение в новом слое разложено около расхода принятого слоя, поэтому сеть из волновых
/// дуг линейна. Массовые расходы положительны от начала дуги к концу, давления абсолютные.
/// </remarks>
public readonly record struct WaveEnds(
    double InletFlow,
    double InletByInlet,
    double InletByOutlet,
    double OutletFlow,
    double OutletByInlet,
    double OutletByOutlet);

/// <summary>Сетка волновой трубы, построенная под внутренний шаг волнового расчёта.</summary>
/// <param name="ArcId">Идентификатор дуги.</param>
/// <param name="WaveSpeed">Замороженная скорость волны c трубы, м/с.</param>
/// <param name="SegmentLength">Длина ячейки метода характеристик cΔt, м.</param>
/// <param name="CharacteristicSegments">Число ячеек метода характеристик N.</param>
/// <param name="RemainderLength">Длина сегмента Прейсмана (остатка или всей короткой трубы), м; ноль, если его нет.</param>
public sealed record WaveGrid(long ArcId, double WaveSpeed, double SegmentLength, int CharacteristicSegments,
    double RemainderLength);

/// <summary>
/// Волновая расчётная труба: метод характеристик с трением по трапеции на ячейках cΔt (Cr = 1) и, если длина не
/// кратна ячейке, сегмент Прейсмана; два слоя профиля и замороженные свойства среды.
/// </summary>
/// <remarks>
/// Порядок: <see cref="EstimateWaveSpeed"/> → <see cref="Build"/> → <see cref="Activate"/> → шаги
/// (<see cref="PrepareStep"/> → решение сети → <see cref="CompleteStep"/>)*. Принятый слой — давления и расходы
/// последнего успешного шага. <see cref="PrepareStep"/> заполняет рабочий слой, <see cref="CompleteStep"/>
/// дописывает концы и обменивает слои; если шаг сети отклонён между ними, принятый слой не изменён. Давления
/// абсолютные, Па; массовый расход, кг/с, положителен от начала дуги к концу.
/// </remarks>
public interface IWaveArc
{
    /// <summary>Показывает, что дуга считается волновой моделью на шаге по времени.</summary>
    bool IsWave { get; }

    /// <summary>Показывает, что труба построена, активна и готова к шагам.</summary>
    /// <remarks>
    /// Пока значение <see langword="true"/>, откат профиля выполняют два слоя дуги, а не снимки стационарного
    /// профиля. Новый стационарный профиль описания трубы, его очистка или активация другой волновой расчётной
    /// трубы того же описания снимает это состояние.
    /// </remarks>
    bool IsFrozen { get; }

    /// <summary>
    /// Возвращает скорость волны c трубы при среднем давлении текущего профиля описания, м/с. Если профиль описания
    /// — принятый слой активной волновой трубы, возвращает её замороженную c: сетка трубы при том же шаге не
    /// меняется. Ничего не меняет.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Профиль не задан, нет состава или модели среды, или волновая модель недопустима для среды и стенки.
    /// </exception>
    double EstimateWaveSpeed();

    /// <summary>
    /// Строит сетку под шаг Δt, замораживает свойства среды по сегментам и переносит на сетку профиль описания как
    /// принятый слой. Источником профиля описания труба не становится до <see cref="Activate"/>.
    /// </summary>
    /// <param name="timeStep">Внутренний шаг Δt, с, положительный и конечный.</param>
    /// <returns>Построенная сетка.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Шаг неконечен или неположителен.</exception>
    /// <exception cref="InvalidOperationException">Как у <see cref="EstimateWaveSpeed"/>.</exception>
    WaveGrid Build(double timeStep);

    /// <summary>
    /// Стационарное представление построенной трубы: сегменты её сетки (ячейки МХ и сегмент Прейсмана) с законами
    /// при замороженных свойствах. Стационарное решение на этих сегментах — точное равновесие волновой схемы.
    /// <see cref="ISegmentedArc.SetSteadyProfile"/> пишет принятый слой трубы, а не профиль описания;
    /// <see cref="ISegmentedArc.ClearProfile"/> не поддерживается.
    /// </summary>
    /// <exception cref="InvalidOperationException">Труба не построена.</exception>
    ISegmentedArc SteadyView { get; }

    /// <summary>Запоминает копию принятого слоя (давления и расходы точек сетки).</summary>
    /// <exception cref="InvalidOperationException">Труба не построена.</exception>
    void SaveLayer();

    /// <summary>
    /// Возвращает принятый слой к копии последнего <see cref="SaveLayer"/>; подготовленный шаг отменяется.
    /// </summary>
    /// <exception cref="InvalidOperationException">Слой не сохранён.</exception>
    void RestoreLayer();

    /// <summary>
    /// Скорость волны при среднем давлении принятого слоя, м/с; для сравнения с замороженной c сетки.
    /// </summary>
    /// <exception cref="InvalidOperationException">Труба не построена.</exception>
    double CurrentWaveSpeed();

    /// <summary>Делает построенную трубу источником профиля описания.</summary>
    /// <exception cref="InvalidOperationException">Труба не построена.</exception>
    void Activate();

    /// <summary>Концы развязаны: есть хотя бы одна ячейка метода характеристик. Определено после <see cref="Build"/>.</summary>
    bool HasDecoupledEnds { get; }

    /// <summary>
    /// Считает внутренние точки нового слоя в рабочий буфер и возвращает закон концов. Принятый слой не меняется.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Труба не активна, либо в новом слое неположительное или неконечное давление или неконечный расход.
    /// </exception>
    WaveEnds PrepareStep();

    /// <summary>Записывает значения концов в рабочий слой, восстанавливает стык и делает рабочий слой принятым.</summary>
    /// <param name="inletPressure">Давление на входе, Па.</param>
    /// <param name="inletMassFlowRate">Массовый расход на входе, кг/с.</param>
    /// <param name="outletPressure">Давление на выходе, Па.</param>
    /// <param name="outletMassFlowRate">Массовый расход на выходе, кг/с.</param>
    /// <exception cref="InvalidOperationException">
    /// Шаг не подготовлен методом <see cref="PrepareStep"/> или давление стыка недопустимо.
    /// </exception>
    void CompleteStep(double inletPressure, double inletMassFlowRate, double outletPressure, double outletMassFlowRate);
}
