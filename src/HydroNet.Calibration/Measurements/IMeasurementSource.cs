namespace HydroNet.Calibration.Measurements;

/// <summary>Источник измерений: таблица, база данных или ряд в памяти.</summary>
public interface IMeasurementSource
{
    /// <summary>Читает измерения всех точек за период по неубыванию времени.</summary>
    /// <param name="from">Начало периода UTC, включительно, или <see langword="null"/> — с начала данных.</param>
    /// <param name="to">Конец периода UTC, не включительно, или <see langword="null"/> — до конца данных.</param>
    /// <param name="token">Токен отмены.</param>
    /// <remarks>
    /// Порядок точек с одинаковым временем любой. Архив бывает большим, поэтому измерения следует отдавать по мере чтения.
    /// Одинаковые коды качества лучше отдавать одним объектом строки.
    /// </remarks>
    IAsyncEnumerable<Sample> ReadAsync(DateTime? from, DateTime? to, CancellationToken token);

    /// <summary>Предупреждения последнего завершённого чтения на русском. Проверка архива включает их в результат.</summary>
    IReadOnlyList<string> Warnings => [];
}
