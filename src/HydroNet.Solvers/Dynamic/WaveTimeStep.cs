namespace HydroNet.Solvers.Dynamic;

/// <summary>Выбор внутреннего шага волнового расчёта Δt = 1/k с.</summary>
internal static class WaveTimeStep
{
    /// <summary>Допуск, при котором отношение c_max/Δx_max, отличное от целого на округление, считается целым.</summary>
    private const double RatioTolerance = 1e-9;

    /// <summary>
    /// Возвращает наименьшее целое k ≥ 1, при котором ячейка самой быстрой трубы c_max/k не длиннее Δx_max, и
    /// шаг Δt = 1/k с. Любой шаг пользователя в целых секундах делится на такой Δt нацело.
    /// </summary>
    /// <param name="maxWaveSpeed">Наибольшая скорость волны c_max, м/с.</param>
    /// <param name="maxSegmentLength">Наибольшая длина ячейки Δx_max, м.</param>
    /// <exception cref="ArgumentOutOfRangeException">Аргумент неконечен или неположителен.</exception>
    public static (int Divisions, double TimeStep) Choose(double maxWaveSpeed, double maxSegmentLength)
    {
        RequirePositive(maxWaveSpeed, nameof(maxWaveSpeed));
        RequirePositive(maxSegmentLength, nameof(maxSegmentLength));
        var ratio = Math.Ceiling(maxWaveSpeed / maxSegmentLength - RatioTolerance);
        if (ratio > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maxSegmentLength), maxSegmentLength,
                "Внутренний шаг меньше 1/int.MaxValue с.");
        var divisions = Math.Max(1, (int)ratio);
        return (divisions, 1.0 / divisions);
    }

    private static void RequirePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentOutOfRangeException(name, value, "Значение должно быть положительным и конечным.");
    }
}
