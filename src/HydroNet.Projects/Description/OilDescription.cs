using HydroNet.Fluids.Oil;

namespace HydroNet.Projects.Description;

/// <summary>Паспорт нефти.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди нефтей.</param>
/// <param name="Density">Плотность при <paramref name="ReferencePressure"/>, кг/м³.</param>
/// <param name="Viscosity">Данные кинематической вязкости, м²/с.</param>
/// <param name="PourPoint">Температура застывания, К.</param>
/// <param name="ReferencePressure">Опорное абсолютное давление, Па.</param>
/// <param name="BulkModulus">Модуль объёмной упругости, Па. <see langword="null"/> — несжимаемая нефть.</param>
/// <param name="HeatCapacity">Удельная теплоёмкость, Дж/(кг·К). <see langword="null"/> — по формуле Крэга.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record OilDescription(
    long Id,
    double Density,
    ViscosityData Viscosity,
    double PourPoint,
    double ReferencePressure = 101325,
    double? BulkModulus = null,
    double? HeatCapacity = null,
    string? Name = null)
{
    // The solvers do not use the heat transfer coefficient of the passport.
    internal OilPassport ToPassport() => new(Id, Id, Density, ReferencePressure, BulkModulus, Viscosity,
        HeatCapacity, PourPoint, HeatTransferCoefficient: 0);
}
