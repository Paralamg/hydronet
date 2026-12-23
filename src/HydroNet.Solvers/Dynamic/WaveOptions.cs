using HydroNet.Abstractions.Waves;
using HydroNet.Solvers.Hydraulic;


namespace HydroNet.Solvers.Dynamic;

/// <summary>Параметры волнового расчёта <see cref="DynamicSolver"/>.</summary>
public sealed record WaveOptions
{
    /// <summary>
    /// Включает перенос партий, смешение в узлах и обновление состава и температуры в ячейках.
    /// По умолчанию включён. При отключении труба использует состав и температуру на своём начале
    /// при инициализации. Очереди партий не сохраняются, <see cref="InitialBatches"/> должен быть пустым.
    /// </summary>
    public bool EnableBatchTracking { get; init; } = true;

    /// <summary>Начальное заполнение по ID волновой дуги. При продолжении сохраняется очередь.</summary>
    public IReadOnlyDictionary<long, WaveFill> InitialBatches { get; init; } = new Dictionary<long, WaveFill>();

    /// <summary>Допуски слияния партий и обновления свойств сегментов.</summary>
    public BatchTolerance BatchTolerance { get; init; } = new();

    /// <summary>
    /// Наибольшая длина ячейки волновой сетки Δx_max на всю сеть, м; положительная и конечная. Задаёт точность:
    /// внутренний шаг Δt = 1/k с выбирается так, что ячейка самой быстрой трубы c_max·Δt не длиннее этого значения.
    /// </summary>
    public required double MaxSegmentLength { get; init; }

    /// <summary>
    /// Относительное отклонение скорости волны при текущем давлении от замороженной, выше которого труба попадает
    /// в предупреждения после шага; неотрицательное и конечное.
    /// </summary>
    public double WaveSpeedTolerance { get; init; } = 0.01;

    /// <summary>
    /// Верхняя граница числа потоков подготовки волновых труб, решения узловой системы на шаге и обновления
    /// ячеек партий.
    /// Ноль означает автоматический выбор (до четырёх потоков для партий), единица — последовательный расчёт.
    /// Малые группы и дуги без поддержки параллельного обновления обрабатываются последовательно.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; }

    /// <summary>Допуски МГГ для стационарного прохода, находящего начальное равновесие волновых сеток.</summary>
    public HydraulicOptions Hydraulic { get; init; } = new();
}
