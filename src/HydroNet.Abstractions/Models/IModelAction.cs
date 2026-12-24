namespace HydroNet.Abstractions.Models;

/// <summary>Управляющее действие над моделью одного объекта сети: узла или дуги.</summary>
/// <remarks>
/// Действие — неизменяемые данные. Решатель и граф применяют только <see cref="IArcAction"/> и
/// <see cref="INodeAction"/>: идентификаторы узлов и дуг независимы и могут совпадать.
/// </remarks>
public interface IModelAction
{
    /// <summary>Идентификатор объекта: дуги для <see cref="IArcAction"/>, узла для <see cref="INodeAction"/>.</summary>
    long TargetId { get; }
}

/// <summary>Управляющее действие над моделью дуги.</summary>
public interface IArcAction : IModelAction
{
    /// <summary>Меняет заданное значение модели и возвращает действие, восстанавливающее прежнее.</summary>
    /// <param name="model">Модель дуги с идентификатором <see cref="IModelAction.TargetId"/>.</param>
    /// <returns>Обратное действие над той же дугой.</returns>
    /// <remarks>
    /// Расчётное состояние (<see cref="IArcModel.InletFlow"/>, <see cref="IArcModel.OutletFlow"/>, профили) не
    /// меняется. При исключении модель должна остаться прежней.
    /// </remarks>
    /// <exception cref="ArgumentException">Модель другого типа или недопустимое значение.</exception>
    IArcAction Apply(IArcModel model);
}

/// <summary>Управляющее действие над моделью узла.</summary>
public interface INodeAction : IModelAction
{
    /// <summary>Меняет заданное значение модели и возвращает действие, восстанавливающее прежнее.</summary>
    /// <param name="model">Модель узла с идентификатором <see cref="IModelAction.TargetId"/>.</param>
    /// <returns>Обратное действие над тем же узлом.</returns>
    /// <remarks>
    /// Расчётное состояние <see cref="INodeModel.CalcFlow"/> и тип границы не меняются. При исключении модель
    /// должна остаться прежней.
    /// </remarks>
    /// <exception cref="ArgumentException">Модель другого типа, другой тип границы или недопустимое значение.</exception>
    INodeAction Apply(INodeModel model);
}
