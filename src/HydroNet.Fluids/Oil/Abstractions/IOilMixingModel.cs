namespace HydroNet.Fluids.Oil.Abstractions;

/// <summary>Правило смешения партий нефти при общих рабочих условиях.</summary>
public interface IOilMixingModel
{
    /// <summary>Вычисляет выбранное свойство смеси и его производную по давлению при постоянной температуре.</summary>
    /// <param name="mix">Смесь партий нефти.</param>
    /// <param name="p">Абсолютное давление, Па.</param>
    /// <param name="t">Температура, К.</param>
    /// <param name="viscosity">Для вязкости задайте <see langword="true"/>, для плотности — <see langword="false"/>.</param>
    /// <returns>
    /// Кинематическая вязкость в м²/с и её производная в м²/(с·Па)
    /// или плотность в кг/м³ и её производная в кг/(м³·Па).
    /// </returns>
    (double Value, double Dp) Evaluate(OilMixture mix, double p, double t, bool viscosity);
}
