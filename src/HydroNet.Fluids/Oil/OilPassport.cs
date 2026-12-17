namespace HydroNet.Fluids.Oil;

/// <summary>Неизменяемый паспорт партии нефти.</summary>
/// <param name="Id">Стабильный идентификатор партии.</param>
/// <param name="SourceId">Идентификатор источника нефти.</param>
/// <param name="Density">Плотность при <see cref="ReferencePressure"/>, кг/м³.</param>
/// <param name="ReferencePressure">Опорное абсолютное давление, Па.</param>
/// <param name="BulkModulus">Модуль объёмной упругости, Па. <see langword="null"/> задаёт несжимаемую нефть.</param>
/// <param name="Viscosity">Данные для расчёта кинематической вязкости.</param>
/// <param name="HeatCapacity">Удельная теплоёмкость, Дж/(кг·К). <see langword="null"/> задаёт формулу Крэга.</param>
/// <param name="PourPoint">Температура застывания, К.</param>
/// <param name="HeatTransferCoefficient">Коэффициент внутренней теплоотдачи, Вт/(м²·К).</param>
public sealed record OilPassport(
    long Id,
    long SourceId,
    double Density,
    double ReferencePressure,
    double? BulkModulus,
    ViscosityData Viscosity,
    double? HeatCapacity,
    double PourPoint,
    double HeatTransferCoefficient);
