using HydroNet.Fluids.Oil;

namespace HydroNet.Projects.Description;

/// <summary>Паспорт нефти.</summary>
/// <param name="Name">Имя нефти.</param>
/// <param name="Density">Плотность при <paramref name="ReferencePressure"/>, кг/м³.</param>
/// <param name="Viscosity">Данные кинематической вязкости, м²/с.</param>
/// <param name="PourPoint">Температура застывания, К.</param>
/// <param name="ReferencePressure">Опорное абсолютное давление, Па.</param>
/// <param name="BulkModulus">Модуль объёмной упругости, Па. <see langword="null"/> — несжимаемая нефть.</param>
/// <param name="HeatCapacity">Удельная теплоёмкость, Дж/(кг·К). <see langword="null"/> — по формуле Крэга.</param>
public sealed record OilDescription(
    string Name,
    double Density,
    ViscosityData Viscosity,
    double PourPoint,
    double ReferencePressure = 101325,
    double? BulkModulus = null,
    double? HeatCapacity = null)
{
    // The solvers do not use the heat transfer coefficient of the passport.
    internal OilPassport ToPassport(long id) => new(id, id, Density, ReferencePressure, BulkModulus, Viscosity,
        HeatCapacity, PourPoint, HeatTransferCoefficient: 0);
}
