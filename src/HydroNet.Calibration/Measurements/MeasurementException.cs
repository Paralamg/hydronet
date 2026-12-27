namespace HydroNet.Calibration.Measurements;

/// <summary>Измерения не удалось прочитать.</summary>
public sealed class MeasurementException : Exception
{
    /// <summary>Создаёт исключение.</summary>
    /// <param name="message">Текст на русском; место ошибки уже названо в нём.</param>
    /// <param name="line">Номер строки, начиная с 1, или <see langword="null"/>.</param>
    /// <param name="inner">Причина или <see langword="null"/>.</param>
    public MeasurementException(string message, long? line = null, Exception? inner = null) : base(message, inner) => Line = line;

    /// <summary>Номер строки файла, начиная с 1, или <see langword="null"/>.</summary>
    public long? Line { get; }
}
