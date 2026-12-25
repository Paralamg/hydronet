using HydroNet.Models.Pipes;

namespace HydroNet.Projects.Description;

/// <summary>Труба постоянного диаметра.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел начала. Расход от начала к концу положителен.</param>
/// <param name="To">Узел конца.</param>
/// <param name="InnerDiameter">Внутренний диаметр, м.</param>
/// <param name="Roughness">Эквивалентная шероховатость, м; ноль — гладкая труба.</param>
/// <param name="Profile">Номер профиля трассы.</param>
/// <param name="Start">Координата начала трубы на профиле, м; <see langword="null"/> — начало профиля.</param>
/// <param name="End">
/// Координата конца трубы на профиле, м, больше <paramref name="Start"/>; <see langword="null"/> — конец профиля.
/// Длина трубы равна разности координат.
/// </param>
/// <param name="GridStep">Наибольший шаг расчётной сетки, м.</param>
/// <param name="FrictionMultiplier">Безразмерный множитель коэффициента гидравлического сопротивления.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record PipeDescription(
    long Id,
    long From,
    long To,
    double InnerDiameter,
    double Roughness,
    long Profile,
    double? Start = null,
    double? End = null,
    double GridStep = 500,
    double FrictionMultiplier = 1,
    string? Name = null)
{
    /// <summary>Points of the pipe in route positions, the ends included. Heights at the ends are interpolated.</summary>
    internal List<ElevationPoint> Cut(IReadOnlyList<ElevationPoint> route)
    {
        var (start, end) = (Start ?? route[0].Coordinate, End ?? route[^1].Coordinate);
        return
        [
            new(start, HeightAt(route, start)),
            .. route.Where(point => point.Coordinate > start && point.Coordinate < end),
            new(end, HeightAt(route, end))
        ];
    }

    private static double HeightAt(IReadOnlyList<ElevationPoint> route, double position)
    {
        var next = 1;
        while (next < route.Count - 1 && route[next].Coordinate < position)
            next++;
        var (a, b) = (route[next - 1], route[next]);
        return position == b.Coordinate
            ? b.Height
            : a.Height + (b.Height - a.Height) * (position - a.Coordinate) / (b.Coordinate - a.Coordinate);
    }
}
