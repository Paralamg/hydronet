namespace HydroNet.Abstractions.Models;

/// <summary>Величина, заданная в <see cref="INodeModel.Flow"/>.</summary>
public enum NodeBorderType
{
    /// <summary>Задано абсолютное давление. Внешний расход вычисляется.</summary>
    Pressure = 1,

    /// <summary>
    /// Задан внешний <see cref="Flow.MassFlowRate"/> в кг/с.
    /// Для внутреннего узла он равен нулю.
    /// </summary>
    MassFlowRate = 2
}
