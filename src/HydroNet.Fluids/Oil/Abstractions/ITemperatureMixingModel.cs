namespace HydroNet.Fluids.Oil.Abstractions;

/// <summary>Связывает температуру и удельную энтальпию смеси без учёта давления и теплоты смешения.</summary>
public interface ITemperatureMixingModel
{
    /// <summary>Вычисляет удельную энтальпию смеси относительно 293,15 К.</summary>
    /// <param name="mix">Смесь партий нефти с массовыми долями.</param>
    /// <param name="t">Абсолютная температура, К.</param>
    /// <returns>Удельная энтальпия, Дж/кг.</returns>
    double SpecificEnthalpy(OilMixture mix, double t);

    /// <summary>Восстанавливает температуру на участке положительной теплоёмкости.</summary>
    /// <param name="mix">Смесь партий нефти с массовыми долями.</param>
    /// <param name="h">Удельная энтальпия относительно 293,15 К, Дж/кг.</param>
    /// <returns>Абсолютная температура, К.</returns>
    double Temperature(OilMixture mix, double h);
}
