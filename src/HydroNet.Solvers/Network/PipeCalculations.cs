using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Solvers.Network;

/// <summary>Выбор расчётного представления дуги для режима расчёта.</summary>
internal static class PipeCalculations
{
    /// <summary>
    /// Возвращает расчётную трубу описания <see cref="IPipeArc"/> для режима расчёта, а для других дуг — саму модель.
    /// </summary>
    /// <param name="model">Модель дуги.</param>
    /// <param name="kind">Режим расчёта.</param>
    public static object For(IArcModel model, CalculationKind kind) =>
        model is IPipeArc pipe ? pipe.CreateCalculation(kind) : model;
}
