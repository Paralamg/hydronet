namespace HydroNet.Abstractions.Waves;

/// <summary>Волновая дуга с очередью партий нефти.</summary>
public interface IWaveBatchArc : IWaveArc
{
    /// <summary>До оценки скорости волны задаёт заполнение, резервный состав и допуски. Существующая очередь имеет приоритет.</summary>
    void ConfigureBatches(WaveFill? fill, WaveFluid? fallback, BatchTolerance tolerance);

    /// <summary>Шаг, с, и замороженная скорость, м/с, для точного продолжения на прежней сетке.</summary>
    (double TimeStep, double WaveSpeed)? PreviousGrid => null;

    /// <summary>Уточняет массы и свойства сегментов по принятому профилю давления.</summary>
    void FinishInitialization();

    /// <summary>Требуется ли пересчёт стационарного профиля после <see cref="FinishInitialization"/>.</summary>
    bool RequiresSteadyRefresh { get; }

    /// <summary>Возвращает снимок за время O(числа сегментов + числа партий).</summary>
    WaveBatchProfile GetBatchProfile();

    /// <summary>Снимает выходы до <see cref="Inject"/>. Обе массы в кг положительны от начала к концу.</summary>
    (WaveFluid? Start, WaveFluid? End) Withdraw(double startMass, double endMass);

    /// <summary>Добавляет входы после смешения в узлах. Обе массы в кг положительны от начала к концу.</summary>
    void Inject(double startMass, double endMass, WaveFluid? start, WaveFluid? end);

    /// <summary>
    /// Разрешает выполнять <see cref="RefreshBatchCells"/> одновременно с обновлением других дуг.
    /// Дуга должна владеть рабочими буферами и использовать потокобезопасную модель свойств.
    /// </summary>
    bool SupportsParallelRefresh => false;

    /// <summary>После <see cref="Inject"/> обновляет свойства изменившихся ячеек для следующего шага.</summary>
    void RefreshBatchCells();

    /// <summary>Единственная партия при совпадении её свойств со всеми ячейками, иначе null.</summary>
    WaveFluid? UniformFluid => null;

    /// <summary>Перенос при однородной нефти <see cref="UniformFluid"/> в связной компоненте. Обе массы в кг положительны от начала к концу.</summary>
    void AdvanceUniform(double startMass, double endMass)
    {
        var fluid = UniformFluid ?? throw new InvalidOperationException("Не задана однородная нефть.");
        Withdraw(startMass, endMass);
        Inject(startMass, endMass, fluid, fluid);
        RefreshBatchCells();
    }
}
