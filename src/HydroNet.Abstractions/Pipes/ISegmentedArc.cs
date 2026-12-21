using HydroNet.Abstractions.Hydraulics;

namespace HydroNet.Abstractions.Pipes;

/// <summary>Дуга, разбитая на равные сегменты со стационарным законом на каждом сегменте.</summary>
/// <remarks>
/// Точки сетки нумеруются от начала дуги к концу: 0…<see cref="SegmentCount"/>, сегмент k лежит
/// между точками k и k+1. Давления абсолютные, Па; массовый расход G, кг/с, положителен
/// от начала к концу дуги.
/// </remarks>
public interface ISegmentedArc
{
    /// <summary>Число сегментов N ≥ 1.</summary>
    int SegmentCount { get; }

    /// <summary>Показывает, что стационарный профиль задан методом <see cref="SetSteadyProfile"/>.</summary>
    bool HasProfile { get; }

    /// <summary>Вычисляет невязку закона сегмента и её производные за O(1).</summary>
    /// <param name="segment">Номер сегмента от 0 до <see cref="SegmentCount"/> − 1.</param>
    /// <param name="inletPressure">Давление в начале сегмента, Па.</param>
    /// <param name="outletPressure">Давление в конце сегмента, Па.</param>
    /// <param name="massFlowRate">Массовый расход через сегмент, кг/с.</param>
    ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate);

    /// <summary>Возвращает наклон секущей невязки сегмента по расходу около нуля, Па·с/кг.</summary>
    /// <param name="segment">Номер сегмента.</param>
    /// <param name="inletPressure">Давление в начале сегмента, Па.</param>
    /// <param name="outletPressure">Давление в конце сегмента, Па.</param>
    /// <param name="pressureScale">Положительный характерный перепад давления для выбора секущей, Па.</param>
    double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale);

    /// <summary>Возвращает давление в точке сетки, Па.</summary>
    /// <param name="point">Номер точки от 0 до <see cref="SegmentCount"/>.</param>
    /// <exception cref="InvalidOperationException">Профиль ещё не задан.</exception>
    double GetPointPressure(int point);

    /// <summary>Возвращает массовый расход сегмента, кг/с.</summary>
    /// <param name="segment">Номер сегмента.</param>
    /// <exception cref="InvalidOperationException">Профиль ещё не задан.</exception>
    double GetSegmentMassFlowRate(int segment);

    /// <summary>Сохраняет стационарный профиль трубы.</summary>
    /// <param name="pointPressures">Давления в N+1 точках, Па, положительные.</param>
    /// <param name="segmentMassFlowRates">Массовые расходы N сегментов, кг/с.</param>
    void SetSteadyProfile(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates);

    /// <summary>Возвращает дугу в состояние без профиля: <see cref="HasProfile"/> становится <see langword="false"/>.</summary>
    /// <remarks>Используется при откате неудачного расчёта. Повторный вызов без профиля ничего не меняет.</remarks>
    void ClearProfile();
}
