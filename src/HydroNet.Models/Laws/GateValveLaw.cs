namespace HydroNet.Models.Laws;

/// <summary>Сопротивление задвижки в круглой трубе в зависимости от открытия (формулы Борда и Альтшуля).</summary>
/// <remarks>
/// Затвор — круг диаметра трубы, поднятый на высоту h; x = h/d. Доля открытого сечения
/// n = 1 − (2/π)·(arccos x − x·√(1 − x²)). Сжатие струи по Альтшулю ε = 0,57 + 0,043/(1,1 − n). Сжатая струя
/// расширяется до сечения трубы с потерей Борда (1/(ε·n) − 1)², отнесённой к скорости в трубе.
/// При x от 0,125 до 0,625 закон отличается от справочной таблицы не больше чем на 20 %. При большем открытии он
/// завышает сопротивление сильнее, но само сопротивление там меньше 0,4.
/// </remarks>
internal static class GateValveLaw
{
    /// <summary>Коэффициент местного сопротивления ξ, отнесённый к скорости в трубе.</summary>
    /// <param name="opening">Степень открытия h/d, больше 0 и не больше 1.</param>
    /// <param name="openResistance">Сопротивление полностью открытой задвижки.</param>
    /// <returns>ξ; при ничтожно малом открытии переполняется до <see cref="double.PositiveInfinity"/>.</returns>
    internal static double Resistance(double opening, double openResistance)
    {
        // The documented area with arccos x = π/2 − arcsin x, which does not cancel at small openings.
        var openArea = 2 / Math.PI * (Math.Asin(opening) + opening * Math.Sqrt(1 - opening * opening));
        var contraction = 0.57 + 0.043 / (1.1 - openArea);
        var expansion = 1 / (contraction * openArea) - 1;
        return openResistance + expansion * expansion;
    }
}
