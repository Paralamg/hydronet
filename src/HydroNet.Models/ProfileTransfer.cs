namespace HydroNet.Models;

/// <summary>Перенос профиля трубы с одной сетки точек на другую.</summary>
internal static class ProfileTransfer
{
    /// <summary>
    /// Возвращает значения профиля в точках <paramref name="to"/>: копию, если сетки совпадают поточечно, иначе
    /// линейную интерполяцию по <paramref name="from"/>.
    /// </summary>
    /// <param name="from">Координаты исходной сетки по возрастанию, м.</param>
    /// <param name="values">Значения в точках исходной сетки.</param>
    /// <param name="to">Координаты новой сетки по возрастанию в пределах исходной, м.</param>
    /// <remarks>Затраты O(n + m) для n и m точек.</remarks>
    public static double[] Linear(IReadOnlyList<double> from, IReadOnlyList<double> values, IReadOnlyList<double> to)
    {
        if (from.Count == to.Count && from.SequenceEqual(to))
            return values.ToArray();
        var result = new double[to.Count];
        var j = 0;
        for (var i = 0; i < to.Count; i++)
        {
            var x = to[i];
            while (j < from.Count - 2 && from[j + 1] < x)
                j++;
            var (x0, x1) = (from[j], from[j + 1]);
            var share = x1 > x0 ? Math.Clamp((x - x0) / (x1 - x0), 0, 1) : 0;
            result[i] = values[j] + share * (values[j + 1] - values[j]);
        }
        return result;
    }
}
