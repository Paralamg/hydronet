namespace HydroNet.Fluids.Oil.Abstractions;

/// <summary>Модель плотности одной партии нефти.</summary>
public interface IOilDensityModel
{
    /// <summary>Вычисляет плотность и её производную по давлению при постоянной температуре.</summary>
    /// <param name="oil">Паспорт партии.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <returns>Плотность, кг/м³, и производная, кг/(м³·Па).</returns>
    (double Value, double Dp) Evaluate(OilPassport oil, double p, double t);
}
