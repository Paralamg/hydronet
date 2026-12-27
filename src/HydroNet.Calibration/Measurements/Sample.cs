namespace HydroNet.Calibration.Measurements;

/// <summary>Одно измерение.</summary>
/// <param name="Time">Время UTC.</param>
/// <param name="DataPoint">Номер точки данных проекта.</param>
/// <param name="Value">Значение в СИ; <see cref="double.NaN"/>, если его нет.</param>
/// <param name="Quality">Код признака качества SCADA или <see langword="null"/>.</param>
public readonly record struct Sample(DateTime Time, long DataPoint, double Value, string? Quality);
