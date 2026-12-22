namespace HydroNet.Scaling.Report;

/// <summary>Наклон зависимости времени от размера в логарифмических осях.</summary>
public static class Slopes
{
    /// <summary>
    /// Находит <c>b</c> в <c>log(Time) = a + b·log(Size)</c> методом наименьших квадратов.
    /// </summary>
    /// <param name="points">Пары «размер, время».</param>
    /// <returns>
    /// Наклон; null, если точек меньше трёх, есть неположительные значения или все размеры одинаковы.
    /// </returns>
    public static double? Fit(IReadOnlyList<(double Size, double Time)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 3 || points.Any(p => !(p.Size > 0 && p.Time > 0)))
            return null;

        var logs = points.Select(p => (X: Math.Log(p.Size), Y: Math.Log(p.Time))).ToArray();
        var meanX = logs.Average(p => p.X);
        var meanY = logs.Average(p => p.Y);
        var spread = logs.Sum(p => (p.X - meanX) * (p.X - meanX));
        return spread > 0 ? logs.Sum(p => (p.X - meanX) * (p.Y - meanY)) / spread : null;
    }
}
