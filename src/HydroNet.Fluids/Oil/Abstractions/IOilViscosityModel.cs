namespace HydroNet.Fluids.Oil.Abstractions;

/// <summary>Модель кинематической вязкости одной партии нефти.</summary>
public interface IOilViscosityModel
{
    /// <summary>Вычисляет кинематическую вязкость и её производную по давлению при постоянной температуре.</summary>
    /// <param name="oil">Паспорт партии.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <returns>Кинематическая вязкость, м²/с, и производная, м²/(с·Па).</returns>
    (double Value, double Dp) Evaluate(OilPassport oil, double p, double t);
}
