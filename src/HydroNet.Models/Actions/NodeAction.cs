using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Actions;

/// <summary>Основа действия над узлом с моделью типа <typeparamref name="TModel"/>.</summary>
/// <typeparam name="TModel">Тип модели, к которой применимо действие.</typeparam>
/// <param name="NodeId">Идентификатор узла.</param>
public abstract record NodeAction<TModel>(long NodeId) : INodeAction
    where TModel : class, INodeModel
{
    long IModelAction.TargetId => NodeId;

    INodeAction INodeAction.Apply(INodeModel model)
    {
        Guard.IsNotNull(model);
        var typed = model as TModel ?? throw new ArgumentException(
            $"Действие {GetType().Name} над узлом {NodeId} требует модель {typeof(TModel).Name}, а задана {model.GetType().Name}.",
            nameof(model));
        try
        {
            return Apply(typed);
        }
        catch (ArgumentException error)
        {
            // The model guards know neither the action nor the object; the record text names both and the value.
            throw new ArgumentException($"Действие {this} отклонено: {error.Message}", error);
        }
    }

    /// <summary>Меняет заданное значение модели и возвращает обратное действие.</summary>
    /// <remarks>
    /// К сообщению <see cref="ArgumentException"/> основа добавляет само действие с идентификатором и значением;
    /// исходное исключение остаётся в <see cref="Exception.InnerException"/>.
    /// </remarks>
    /// <param name="model">Модель узла. При исключении должна остаться прежней.</param>
    protected abstract INodeAction Apply(TModel model);
}
