namespace HydroNet.Fluids.Oil;

/// <summary>Неизменяемые исходные данные для расчёта кинематической вязкости нефти.</summary>
public abstract record ViscosityData
{
    private ViscosityData()
    {
    }

    /// <summary>Постоянная кинематическая вязкость.</summary>
    /// <param name="Nu">Кинематическая вязкость, м²/с.</param>
    public sealed record Constant(double Nu) : ViscosityData;

    /// <summary>Коэффициенты экспоненциального закона Филонова — Рейнольдса.</summary>
    /// <param name="T0">Опорная температура, К.</param>
    /// <param name="Nu0">Кинематическая вязкость при <see cref="T0"/>, м²/с.</param>
    /// <param name="K">Температурный коэффициент, К⁻¹.</param>
    public sealed record Exponential(double T0, double Nu0, double K) : ViscosityData;

    /// <summary>Табличные значения кинематической вязкости.</summary>
    /// <param name="Nu0">Кинематическая вязкость при 273,15 К, м²/с.</param>
    /// <param name="Nu20">Кинематическая вязкость при 293,15 К, м²/с.</param>
    /// <param name="Nu50">Кинематическая вязкость при 323,15 К, м²/с.</param>
    public sealed record Table(double Nu0, double Nu20, double Nu50) : ViscosityData;
}
