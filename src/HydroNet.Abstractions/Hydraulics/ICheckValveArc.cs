namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Обратный клапан: пропускает среду только от начала дуги к концу.</summary>
/// <remarks>
/// Положение выбирает гидравлический решатель: после сходимости он закрывает клапан с обратным расходом и открывает
/// закрытый клапан, у начала которого давление выше, чем у конца, затем решает ту же задачу снова. При отказе расчёта
/// прежнее положение возвращается. Закрытый клапан подчиняется правилам <see cref="IClosableArc"/>.
/// </remarks>
public interface ICheckValveArc : IClosableArc
{
    /// <summary>Задаёт положение клапана; вызывает решатель. Состояния концов при этом не меняются.</summary>
    /// <param name="closed"><see langword="true"/> — закрыть, <see langword="false"/> — открыть.</param>
    void SetClosed(bool closed);
}
