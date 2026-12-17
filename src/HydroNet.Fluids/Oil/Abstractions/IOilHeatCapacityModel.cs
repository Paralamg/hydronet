namespace HydroNet.Fluids.Oil.Abstractions;

/// <summary>Линейная зависимость удельной теплоёмкости партии нефти от температуры.</summary>
public interface IOilHeatCapacityModel
{
    /// <summary>Определяет коэффициенты закона c(T) = A + B·T для температуры T в К.</summary>
    /// <param name="oil">Паспорт партии.</param>
    /// <returns>Свободный член A в Дж/(кг·К) и наклон B в Дж/(кг·К²).</returns>
    (double A, double B) Coefficients(OilPassport oil);
}
