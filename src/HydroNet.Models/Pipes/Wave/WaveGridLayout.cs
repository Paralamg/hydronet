namespace HydroNet.Models.Pipes.Wave;

/// <summary>
/// Раскладка волновой трубы под шаг Δt: N ячеек метода характеристик длиной cΔt (Cr = 1) и остаток, который
/// считается сегментом Прейсмана.
/// </summary>
/// <param name="CharacteristicSegments">Число ячеек МХ2 N = ⌊L/(cΔt)⌋.</param>
/// <param name="CellLength">Длина ячейки cΔt, м.</param>
/// <param name="RemainderLength">Остаток L − N·cΔt, м; ноль, если длина кратна ячейке.</param>
internal readonly record struct WaveGridLayout(int CharacteristicSegments, double CellLength, double RemainderLength)
{
    /// <summary>Относительный допуск, в пределах которого длина считается кратной ячейке.</summary>
    private const double Tolerance = 1e-9;

    /// <summary>Раскладывает трубу длиной <paramref name="length"/> под скорость волны и шаг.</summary>
    /// <param name="length">Длина трубы L, м.</param>
    /// <param name="waveSpeed">Скорость волны c, м/с.</param>
    /// <param name="timeStep">Шаг Δt, с.</param>
    /// <exception cref="ArgumentOutOfRangeException">Аргумент неконечен или неположителен.</exception>
    public static WaveGridLayout Create(double length, double waveSpeed, double timeStep)
    {
        RequirePositive(length, nameof(length));
        RequirePositive(waveSpeed, nameof(waveSpeed));
        RequirePositive(timeStep, nameof(timeStep));
        var cell = waveSpeed * timeStep;
        var ratio = Math.Floor(length / cell + Tolerance);
        if (ratio > PipeModel.MaxSegmentCount)
            throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                $"Волновая сетка трубы длиной {length} м превышает {PipeModel.MaxSegmentCount} ячеек.");
        var cells = (int)ratio;
        var remainder = length - cells * cell;
        if (Math.Abs(remainder) <= Tolerance * length)
            remainder = 0;
        return new WaveGridLayout(cells, cell, remainder);
    }

    private static void RequirePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentOutOfRangeException(name, value, "Значение должно быть положительным и конечным.");
    }
}
