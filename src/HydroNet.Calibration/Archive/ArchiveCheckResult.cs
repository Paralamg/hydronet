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
