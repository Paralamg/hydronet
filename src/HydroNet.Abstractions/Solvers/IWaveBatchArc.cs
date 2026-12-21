namespace HydroNet.Abstractions.Solvers;

/// <summary>Волновая дуга с очередью партий нефти.</summary>
public interface IWaveBatchArc : IWaveArc
{
    /// <summary>До оценки скорости волны задаёт заполнение, резервный состав и допуски. Существующая очередь имеет приоритет.</summary>
    void ConfigureBatches(WaveFill? fill, WaveFluid? fallback, BatchTolerance tolerance);

    /// <summary>Уточняет массы и свойства сегментов по принятому профилю давления.</summary>
    void FinishInitialization();

    /// <summary>Требуется ли пересчёт стационарного профиля после <see cref="FinishInitialization"/>.</summary>
    bool RequiresSteadyRefresh { get; }

    /// <summary>Возвращает снимок за время O(числа сегментов + числа партий).</summary>
    WaveBatchProfile GetBatchProfile();
}
