using HydroNet.Scaling.Networks;

namespace HydroNet.Scaling.Measure;

/// <summary>Параметры одной точки ряда размеров.</summary>
/// <param name="Series">Имя ряда.</param>
/// <param name="Network">Имя сети: druzhba или synthetic.</param>
/// <param name="Size">Уровень «Дружбы» или масштаб синтетической сети.</param>
/// <param name="Dx">Наибольший шаг сетки труб, м.</param>
/// <param name="Batches">Начальное заполнение партиями и перенос партий.</param>
/// <param name="Threads">Верхняя граница числа потоков волнового расчёта.</param>
/// <param name="Interval">Измеряемый интервал модельного времени, с.</param>
/// <param name="Seed">Зерно генератора синтетической сети.</param>
public sealed record RunSpec(string Series, string Network, int Size, double Dx, bool Batches,
    int Threads, double Interval, int Seed);

/// <summary>Накопленные длительности стадий шага, мс.</summary>
/// <param name="PrepareMs">Обновление границ и закрытий и подготовка двухполюсников.</param>
/// <param name="HydraulicMs">Узловой расчёт МГГ.</param>
/// <param name="CompleteMs">Завершение шага двухполюсников.</param>
/// <param name="WriteMs">Запись результатов в граф.</param>
/// <param name="TransportMs">Перенос партий.</param>
/// <param name="EvaluateMs">МГГ: вычисление арок, небаланса и проверка допусков.</param>
/// <param name="LinearizeMs">МГГ: линеаризация законов.</param>
/// <param name="AssembleMs">МГГ: сборка узловой системы.</param>
/// <param name="LuMs">МГГ: численные факторизации и решения.</param>
/// <param name="CorrectMs">МГГ: поправки.</param>
/// <param name="StructureMs">МГГ: перестройка структуры с первым решением после неё.</param>
/// <param name="SnapshotMs">Копии принятого состояния перед шагом пользователя для отката.</param>
public sealed record StageTimes(double PrepareMs, double HydraulicMs, double CompleteMs, double WriteMs,
    double TransportMs, double EvaluateMs, double LinearizeMs, double AssembleMs, double LuMs, double CorrectMs,
    double StructureMs, double SnapshotMs);

/// <summary>Итог измерения одной точки ряда.</summary>
/// <param name="Spec">Параметры точки.</param>
/// <param name="Stats">Размер сети.</param>
/// <param name="Points">Число расчётных точек волновых сеток.</param>
/// <param name="SteadyMs">Время стационарного расчёта, мс.</param>
/// <param name="SteadyIterations">Итерации МГГ стационарного расчёта.</param>
/// <param name="InitializeMs">Время инициализации нестационарного решателя, мс.</param>
/// <param name="PublicStepMsPerModelSecond">Время публичного шага на модельную секунду, мс.</param>
/// <param name="NsPerPointUpdate">Наносекунды на обновление одной точки сетки.</param>
/// <param name="NewtonPerInnerStep">Итерации МГГ на внутренний шаг.</param>
/// <param name="LinearSolvesPerInnerStep">Решения линейной системы на внутренний шаг.</param>
/// <param name="BlockCount">Число блоков узловой матрицы.</param>
/// <param name="LargestBlock">Наибольший блок.</param>
/// <param name="NonZeros">Число ненулевых элементов узловой матрицы.</param>
/// <param name="Stages">Стадии шага, суммы за весь интервал <see cref="RunSpec.Interval"/>; null, если не измерялись.</param>
/// <param name="StagesValid">Драйвер стадий совпал с публичным шагом.</param>
/// <param name="PeakWorkingSetMb">Пиковый рабочий набор процесса, МБ.</param>
/// <param name="AllocatedBytesPerModelSecond">Выделенные байты на модельную секунду.</param>
/// <param name="Checksum">Контрольная сумма полей после интервала.</param>
public sealed record RunResult(RunSpec Spec, NetworkStats Stats, long Points, double SteadyMs, int SteadyIterations,
    double InitializeMs, double PublicStepMsPerModelSecond, double NsPerPointUpdate, double NewtonPerInnerStep,
    double LinearSolvesPerInnerStep, int BlockCount, int LargestBlock, int NonZeros, StageTimes? Stages, bool StagesValid,
    double PeakWorkingSetMb, double AllocatedBytesPerModelSecond, string Checksum)
{
    /// <summary>Коммит прогона, в котором получен результат; пусто, если неизвестен.</summary>
    /// <remarks>Ставится родительским процессом при объединении результатов (<see cref="Csv.Merge"/>).</remarks>
    public string Commit { get; init; } = "";

    /// <summary>
    /// Контрольная сумма полей после интервала драйвера стадий; null, если стадии не измерялись. В CSV не пишется.
    /// </summary>
    public string? StageChecksum { get; init; }
}
