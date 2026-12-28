using HydroNet.Projects.Description;


namespace HydroNet.Calibration.Archive;

/// <summary>Причина состояния данных. При равной тяжести главной считается та, что стоит раньше.</summary>
public enum StatusReason
{
    /// <summary>Замечаний нет.</summary>
    None,

    /// <summary>За весь период нет ни одного измерения.</summary>
    NoData,

    /// <summary>Молчание дольше допустимого.</summary>
    Gap,

    /// <summary>Значение застыло, хотя соседи показали смену режима или их нет.</summary>
    Stuck,

    /// <summary>Строка есть, значения нет.</summary>
    MissingValue,

    /// <summary>Плохой код качества.</summary>
    BadQuality,

    /// <summary>Значение вне возможного диапазона.</summary>
    OutOfRange,

    /// <summary>Одиночный скачок.</summary>
    Spike,

    /// <summary>Сомнительный код качества.</summary>
    UncertainQuality,

    /// <summary>Код качества не описан, хотя другие описаны.</summary>
    UnknownQuality,

    /// <summary>Решение инженера.</summary>
    Override
}

/// <summary>Интервал с одним состоянием.</summary>
/// <param name="From">Начало UTC, включительно.</param>
/// <param name="To">Конец UTC, не включительно.</param>
/// <param name="Status">Состояние.</param>
/// <param name="Reason">Причина.</param>
/// <param name="Evidence">Соседние точки, показавшие смену режима при <see cref="StatusReason.Stuck"/>.</param>
/// <param name="Comment">Пояснение инженера или <see langword="null"/>.</param>
public sealed record StatusInterval(DateTime From, DateTime To, DataStatus Status, StatusReason Reason,
    IReadOnlyList<long> Evidence, string? Comment = null);

/// <summary>Сводка точки за окно, по умолчанию 5 минут. Значения в СИ.</summary>
/// <param name="Start">Начало окна UTC.</param>
/// <param name="Median">
/// Медиана, взвешенная по времени действия значений. <see cref="double.NaN"/>, как и <paramref name="Min"/> и
/// <paramref name="Max"/>, если пригодных значений нет.
/// </param>
/// <param name="Min">Наименьшее значение, включая действующее с прошлого окна.</param>
/// <param name="Max">Наибольшее значение, включая действующее с прошлого окна.</param>
/// <param name="Count">Число измерений в окне.</param>
/// <param name="BadCount">Число исключённых среди них.</param>
public readonly record struct WindowSummary(DateTime Start, double Median, double Min, double Max, int Count, int BadCount);

/// <summary>Результат проверки одной точки данных.</summary>
/// <param name="Point">Точка данных.</param>
/// <param name="Intervals">Итог: интервалы покрывают весь период подряд и без наложений, включая пригодные.</param>
/// <param name="Findings">
/// Всё, что нашла проверка, до наложения решений инженера, по времени начала. Интервалы с разными причинами могут пересекаться.
/// </param>
/// <param name="Windows">Сводка по окнам, которые покрывают весь период подряд.</param>
/// <param name="BadSamples">Число исключённых и сомнительных измерений по причинам.</param>
/// <param name="ConflictingDuplicates">Число повторов времени с другим значением; берётся последнее из них.</param>
public sealed record PointCheckResult(
    DataPointDescription Point,
    IReadOnlyList<StatusInterval> Intervals,
    IReadOnlyList<StatusInterval> Findings,
    IReadOnlyList<WindowSummary> Windows,
    IReadOnlyDictionary<StatusReason, long> BadSamples,
    long ConflictingDuplicates);

/// <summary>Результат проверки архива.</summary>
/// <param name="From">Начало периода UTC, включительно.</param>
/// <param name="To">Конец периода UTC, не включительно.</param>
/// <param name="SampleCount">Число прочитанных измерений, включая неизвестные точки.</param>
/// <param name="Points">Точки данных проекта по возрастанию номера.</param>
/// <param name="UnknownDataPoints">Номера, которых нет в проекте, и число их измерений.</param>
/// <param name="QualityCodes">Встреченные коды качества и число измерений с ними у точек проекта.</param>
/// <param name="Warnings">Предупреждения на русском.</param>
public sealed record ArchiveCheckResult(
    DateTime From,
    DateTime To,
    long SampleCount,
    IReadOnlyList<PointCheckResult> Points,
    IReadOnlyDictionary<long, long> UnknownDataPoints,
    IReadOnlyDictionary<string, long> QualityCodes,
    IReadOnlyList<string> Warnings);

/// <summary>Ход проверки архива.</summary>
/// <param name="Time">Время последнего прочитанного измерения UTC.</param>
/// <param name="SampleCount">Число прочитанных измерений.</param>
public readonly record struct ArchiveProgress(DateTime Time, long SampleCount);
