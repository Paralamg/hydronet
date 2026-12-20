namespace HydroNet.Abstractions.Solvers;

/// <summary>Волновая дуга с независимой подготовкой диапазонов ячеек метода характеристик.</summary>
/// <remarks>
/// Вместо <see cref="IWaveArc.PrepareStep"/> вызывают <see cref="BeginPreparation"/>, затем
/// <see cref="PrepareRange(int, int)"/> для разбиения [0, N), где N — <see cref="WaveGrid.CharacteristicSegments"/>.
/// Только эти вызовы для непересекающихся диапазонов разрешено выполнять одновременно.
/// После их завершения вызывают <see cref="PrepareBoundary"/> по возрастанию внутренних границ,
/// затем <see cref="FinishPreparation"/>. При N = 0 подготовку диапазонов и границ пропускают.
/// Принятый слой до <see cref="IWaveArc.CompleteStep"/> не меняется.
/// </remarks>
public interface IRangedWaveArc : IWaveArc
{
    /// <summary>Проверяет готовность дуги и отменяет предыдущую подготовку.</summary>
    void BeginPreparation();

    /// <summary>
    /// Вычисляет источники всех ячеек [start, end), затем внутренние точки (start, end) по возрастанию.
    /// При ошибке во внутренней точке источники уже готовы для проверки левой границы.
    /// Затраты линейны по числу ячеек диапазона.
    /// </summary>
    /// <param name="start">Индекс первой ячейки, начиная с нуля.</param>
    /// <param name="end">Индекс за последней ячейкой, больше start и не больше N.</param>
    void PrepareRange(int start, int end) => PrepareRange(start, end, out _);

    /// <summary>Подготавливает диапазон как <see cref="PrepareRange(int, int)"/> с отметкой готовности источников.</summary>
    /// <param name="start">Индекс первой ячейки, начиная с нуля.</param>
    /// <param name="end">Индекс за последней ячейкой, больше start и не больше N.</param>
    /// <param name="sourcesReady">Установить false до начала расчёта и true после записи всех источников,
    /// до расчёта внутренних точек. При исключении определяет возможность проверки левой границы.</param>
    void PrepareRange(int start, int end, out bool sourcesReady);

    /// <summary>Вычисляет точку между двумя диапазонами с готовыми источниками.</summary>
    /// <param name="point">Индекс первой ячейки правого диапазона, от 1 до N − 1.</param>
    void PrepareBoundary(int point);

    /// <summary>Учитывает возможный сегмент Прейсмана и возвращает закон концов дуги.</summary>
    WaveEnds FinishPreparation();
}
