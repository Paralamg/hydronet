namespace HydroNet.Models.Pipes;

/// <summary>Точка продольного профиля трубы.</summary>
/// <param name="Coordinate">Координата вдоль оси от начала трубы, м.</param>
/// <param name="Height">Высотная отметка, м.</param>
public readonly record struct ElevationPoint(double Coordinate, double Height);

/// <summary>Геометрия трубы и пользовательская сетка.</summary>
/// <param name="Length">Длина, м.</param>
/// <param name="Diameter">Внутренний диаметр, м.</param>
/// <param name="EquivalentRoughness">Эквивалентная шероховатость, м.</param>
/// <param name="SegmentLength">Заданный шаг сетки Δx, м; число сегментов N = ⌈L/Δx⌉, фактический шаг L/N.</param>
/// <param name="Elevations">
/// Ломаная профиля, упорядоченная по возрастанию координаты; первая координата 0, последняя равна <paramref name="Length"/>.
/// </param>
public sealed record PipeGeometry(
    double Length,
    double Diameter,
    double EquivalentRoughness,
    double SegmentLength,
    IReadOnlyList<ElevationPoint> Elevations);

/// <summary>Параметры стенки трубы.</summary>
/// <param name="Thickness">Толщина, м.</param>
/// <param name="YoungModulus">Модуль Юнга, Па.</param>
/// <param name="PoissonRatio">Коэффициент Пуассона, безразмерный.</param>
public sealed record PipeWall(double Thickness, double YoungModulus, double PoissonRatio);

/// <summary>Режим расчёта трубы.</summary>
public enum PipeMode
{
    /// <summary>Сквозная модель: давление и расход меняются без волновой динамики.</summary>
    QuasiSteady = 1,

    /// <summary>Волновая модель (метод характеристик).</summary>
    Wave = 2
}
