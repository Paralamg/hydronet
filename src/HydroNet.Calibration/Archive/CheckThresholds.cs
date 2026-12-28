namespace HydroNet.Calibration.Archive;

/// <summary>Пороги проверки архива.</summary>
public sealed record CheckThresholds
{
    /// <summary>Допустимое молчание точки, если оно не задано в проекте.</summary>
    public TimeSpan DefaultMaxGap { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Окно сводки. Окна выровнены по началу суток UTC, поэтому сутки должны делиться на него без остатка.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Наименьшее отклонение одиночного скачка в погрешностях точки.</summary>
    public double SpikeErrors { get; init; } = 10;

    /// <summary>Наибольшее время действия одиночного скачка.</summary>
    public TimeSpan SpikeDuration { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Время неизменности, после которого точка может считаться застывшей.</summary>
    public TimeSpan StuckDuration { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Сдвиг соседа в его погрешностях, при котором режим считается изменившимся.</summary>
    public double ShiftErrors { get; init; } = 3;

    /// <summary>Наименьший допуск скачка и сдвига объёмного расхода, м³/с.</summary>
    public double MinVolumeFlowTolerance { get; init; } = 0.01;

    /// <summary>Наименьший допуск скачка и сдвига массового расхода, кг/с.</summary>
    public double MinMassFlowTolerance { get; init; } = 10;
}
