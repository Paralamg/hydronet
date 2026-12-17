namespace HydroNet.Abstractions.Models;

/// <summary>Расчётная модель узла сети.</summary>
public interface INodeModel : IComputationalModel
{
    /// <summary>Указывает, какая величина в <see cref="Flow"/> задана.</summary>
    NodeBorderType BorderType { get; }

    /// <summary>
    /// Исходные условия узла. <see cref="BorderType"/> выбирает заданную величину,
    /// второе значение можно использовать как начальное приближение.
    /// </summary>
    HydraulicFlow Flow { get; }

    /// <summary>Текущее расчётное давление и внешний приведённый объёмный расход узла.</summary>
    HydraulicFlow CalcFlow { get; set; }
}
