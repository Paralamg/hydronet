using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;

namespace HydroNet.Abstractions.Pipes;

/// <summary>Режим расчёта, для которого решатель создаёт расчётную трубу.</summary>
public enum CalculationKind
{
    /// <summary>Стационарный расчёт.</summary>
    Steady = 1,

    /// <summary>Волновой нестационарный расчёт.</summary>
    Wave = 2
}

/// <summary>
/// Описание трубы, которую решатели считают через расчётную трубу, создаваемую на расчёт.
/// </summary>
/// <remarks>
/// Описание хранит последний профиль расчёта. Расчётная труба выбирается описанием по режиму расчёта и режиму
/// трубы; решатель различает её тип: <see cref="ISegmentedArc"/> или <see cref="IWaveArc"/>.
/// </remarks>
public interface IPipeArc : IArcModel
{
    /// <summary>Показывает, что у описания есть последний профиль.</summary>
    bool HasProfile { get; }

    /// <summary>
    /// Показывает, что последний профиль — принятый слой замороженной волновой трубы, а не стационарный профиль.
    /// </summary>
    bool HasWaveProfile { get; }

    /// <summary>Создаёт расчётную трубу для режима расчёта.</summary>
    /// <param name="kind">Режим расчёта.</param>
    /// <returns><see cref="ISegmentedArc"/> или <see cref="IWaveArc"/>.</returns>
    /// <exception cref="ArgumentException">Режим расчёта не определён.</exception>
    object CreateCalculation(CalculationKind kind);
}
