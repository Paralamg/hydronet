namespace HydroNet.Abstractions.Models;

/// <summary>Расчётная модель узла сети.</summary>
public interface INodeModel : IComputationalModel
{
    /// <summary>Является ли узел поставщиком с заданным составом и температурой подачи.</summary>
    bool IsProducer { get; }

    /// <summary>Указывает, какая величина в <see cref="Flow"/> задана.</summary>
    NodeBorderType BorderType { get; }

    /// <summary>
    /// Исходные условия узла. <see cref="BorderType"/> выбирает заданную величину,
    /// Для заданного расхода давление задаёт начальное приближение.
    /// У поставщика состав и температура описывают внешнюю подачу.
    /// </summary>
    Flow Flow { get; }

    /// <summary>Давление в Па, внешний массовый расход в кг/с (подача положительна), состав и температура в К после смешения.</summary>
    Flow CalcFlow { get; set; }
}
