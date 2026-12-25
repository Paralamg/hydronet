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
    // Ends computed by a program may miss the end of the profile by a rounding error.
    private const double EndTolerance = 1e-6;

    /// <summary>Route positions of the pipe ends.</summary>
    internal (double Start, double End) Range(IReadOnlyList<ElevationPoint> route)
    {
        var (first, last) = (route[0].Coordinate, route[^1].Coordinate);
        return (Snap(Start ?? first), Snap(End ?? last));

        double Snap(double position) =>
            Math.Abs(position - first) <= EndTolerance ? first : Math.Abs(position - last) <= EndTolerance ? last : position;
    }

    /// <summary>Points of the pipe in route positions, the ends included. Heights at the ends are interpolated.</summary>
    internal List<ElevationPoint> Cut(IReadOnlyList<ElevationPoint> route)
    {
        var (start, end) = Range(route);
        var next = FirstNotBefore(route, start);
        var part = new List<ElevationPoint> { new(start, HeightAt(route, next, start)) };
        if (route[next].Coordinate == start)
            next++;
        for (; route[next].Coordinate < end; next++)
            part.Add(route[next]);
        part.Add(new(end, HeightAt(route, next, end)));
        return part;
    }

    /// <summary>Binary search: thousands of pipes may share one long profile.</summary>
    private static int FirstNotBefore(IReadOnlyList<ElevationPoint> route, double position)
    {
        var (low, high) = (0, route.Count - 1);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (route[middle].Coordinate < position)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    /// <param name="next">Index of the first point not before the position.</param>
    private static double HeightAt(IReadOnlyList<ElevationPoint> route, int next, double position)
    {
        var b = route[next];
        if (b.Coordinate == position)
            return b.Height;
        var a = route[next - 1];
        return a.Height + (b.Height - a.Height) * (position - a.Coordinate) / (b.Coordinate - a.Coordinate);
    }
}
