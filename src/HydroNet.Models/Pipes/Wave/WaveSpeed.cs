using HydroNet.Abstractions.Fluids;

namespace HydroNet.Models.Pipes.Wave;

/// <summary>Скорость волны давления в трубе с упругой стенкой.</summary>
internal static class WaveSpeed
{
    /// <summary>
    /// Вычисляет c = 1/√(ρ·(β_ρ + β_S)), м/с, где β_ρ = (∂ρ/∂p)/ρ и β_S = D·(1 − μ²)/(E·δ), 1/Па.
    /// </summary>
    /// <param name="state">Состояние среды.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="wall">Стенка или <see langword="null"/> для абсолютно жёсткой трубы (β_S = 0).</param>
    /// <exception cref="InvalidOperationException">
    /// Среда несжимаема и стенка не задана, либо скорость не получается конечной и положительной.
    /// </exception>
    internal static double Compute(IFluidState state, double diameter, PipeWall? wall)
    {
        var density = state.Density;
        var fluid = state.DensityPressureDerivative / density;
        var elastic = wall is null
            ? 0
            : diameter * (1 - wall.PoissonRatio * wall.PoissonRatio) / (wall.YoungModulus * wall.Thickness);
        var compliance = fluid + elastic;
        if (compliance == 0)
            throw new InvalidOperationException(
                "Волновой режим требует сжимаемой среды или упругой стенки трубы.");

        var speed = 1 / Math.Sqrt(density * compliance);
        if (!double.IsFinite(speed) || speed <= 0)
            throw new InvalidOperationException("Скорость волны получается недопустимой.");
        return speed;
    }
}
