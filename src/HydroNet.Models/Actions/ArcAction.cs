using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Actions;

/// <summary>Основа действия над дугой с моделью типа <typeparamref name="TModel"/>.</summary>
/// <typeparam name="TModel">Тип модели, к которой применимо действие.</typeparam>
/// <param name="ArcId">Идентификатор дуги.</param>
public abstract record ArcAction<TModel>(long ArcId) : IArcAction
    where TModel : class, IArcModel
{
    long IModelAction.TargetId => ArcId;

    IArcAction IArcAction.Apply(IArcModel model)
    {
        Guard.IsNotNull(model);
        return Apply(model as TModel ?? throw new ArgumentException(
            $"Действие {GetType().Name} над дугой {ArcId} требует модель {typeof(TModel).Name}, а задана {model.GetType().Name}.",
            nameof(model)));
    }

    /// <summary>Меняет заданное значение модели и возвращает обратное действие.</summary>
    /// <param name="model">Модель дуги. При исключении должна остаться прежней.</param>
    protected abstract IArcAction Apply(TModel model);
}
