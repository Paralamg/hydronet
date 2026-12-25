using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Diagnostics;

namespace HydroNet.Projects.Units;

/// <summary>Переводит величины с единицами из текста в СИ. Не зависит от языка системы.</summary>
/// <remarks>
/// Регистр единиц значим. Цифры <c>2</c> и <c>3</c> равнозначны <c>²</c> и <c>³</c>, <c>°С</c> с кириллической С —
/// <c>°C</c>. Дробная часть числа отделяется точкой или запятой, разделители тысяч не допускаются.
/// </remarks>
public static partial class UnitParser
{
    private static readonly Dictionary<Dimension, (string Genitive, (string Unit, double Factor, double Offset)[] Units)>
        Dimensions = new()
        {
            [Dimension.Pressure] = ("давления",
                [("Па", 1, 0), ("кПа", 1e3, 0), ("МПа", 1e6, 0), ("бар", 1e5, 0), ("кгс/см²", 98066.5, 0)]),
            [Dimension.Length] = ("длины", [("мм", 1e-3, 0), ("см", 1e-2, 0), ("м", 1, 0), ("км", 1e3, 0)]),
            [Dimension.VolumeFlowRate] = ("объёмного расхода", [("м³/ч", 1 / 3600.0, 0), ("м³/с", 1, 0)]),
            [Dimension.MassFlowRate] = ("массового расхода",
                [("кг/с", 1, 0), ("кг/ч", 1 / 3600.0, 0), ("т/ч", 1 / 3.6, 0)]),
            [Dimension.Temperature] = ("температуры", [("°C", 1, 273.15), ("К", 1, 0)]),
            [Dimension.KinematicViscosity] = ("вязкости", [("сСт", 1e-6, 0), ("мм²/с", 1e-6, 0), ("м²/с", 1, 0)]),
            [Dimension.Density] = ("плотности", [("кг/м³", 1, 0)]),
            [Dimension.HeatCapacity] = ("теплоёмкости", [("Дж/(кг·К)", 1, 0), ("кДж/(кг·К)", 1e3, 0)]),
            [Dimension.Fraction] = ("доли", [("%", 1e-2, 0), ("доля", 1, 0)])
        };

    /// <summary>Разбирает число с обязательной единицей и переводит его в СИ.</summary>
    /// <param name="text">Текст вида <c>6.3 МПа</c>.</param>
    /// <param name="dimension">Ожидаемая размерность.</param>
    /// <param name="value">Значение в единицах СИ, указанных в <see cref="Dimension"/>; 0 при ошибке.</param>
    /// <param name="error">Причина отказа на русском или <see langword="null"/>.</param>
    public static bool TryParse(string text, Dimension dimension, out double value, out string? error)
    {
        Guard.IsNotNull(text);
        value = 0;
        var match = Quantity().Match(text);
        var unit = match.Groups["unit"].Value;
        if (!TryParseNumber(match.Groups["number"].Value, out var number) || (unit.Length > 0 && char.IsDigit(unit[0])))
        {
            error = $"«{text}» — не число с единицей: дробная часть отделяется точкой или запятой, " +
                    "разделители тысяч не допускаются";
            return false;
        }

        if (unit.Length == 0)
        {
            error = $"у значения «{text}» не указана единица {Describe(dimension)}";
            return false;
        }

        if (!TryGetFactor(unit, dimension, out var factor, out var offset))
        {
            error = $"единица «{unit}» не подходит для {Describe(dimension)}";
            return false;
        }

        value = number * factor + offset;
        error = double.IsFinite(value) ? null : $"«{text}» — слишком большое число";
        return error is null;
    }

    /// <summary>Разбирает конечное число без единицы: знак, цифры, один разделитель дробной части, показатель <c>e</c>.</summary>
    /// <param name="text">Текст числа; пробелы по краям допустимы.</param>
    /// <param name="value">Число; 0 при ошибке.</param>
    public static bool TryParseNumber(string text, out double value)
    {
        Guard.IsNotNull(text);
        value = 0;
        var trimmed = text.Trim();
        if (!Number().IsMatch(trimmed))
            return false;

        var parsed = double.Parse(trimmed.Replace(',', '.').Replace('−', '-'), NumberStyles.Float,
            CultureInfo.InvariantCulture);
        if (!double.IsFinite(parsed))
            return false;
        value = parsed;
        return true;
    }

    /// <summary>Находит перевод единицы в СИ: значение СИ = число · <paramref name="factor"/> + <paramref name="offset"/>.</summary>
    /// <param name="unit">Единица без числа.</param>
    /// <param name="dimension">Размерность, к которой единица должна относиться.</param>
    /// <param name="factor">Множитель; 0, если единица не найдена.</param>
    /// <param name="offset">Сдвиг, отличный от нуля только у °C. К погрешностям и разностям не применяется.</param>
    public static bool TryGetFactor(string unit, Dimension dimension, out double factor, out double offset)
    {
        Guard.IsNotNull(unit);
        Guard.IsTrue(Enum.IsDefined(dimension), nameof(dimension));
        var normalized = unit.Trim().Replace('2', '²').Replace('3', '³')
            .Replace("°С", "°C") // Cyrillic to Latin
            .Replace('K', 'К'); // Latin to Cyrillic
        foreach (var known in Dimensions[dimension].Units)
            if (known.Unit == normalized)
            {
                (factor, offset) = (known.Factor, known.Offset);
                return true;
            }

        (factor, offset) = (0, 0);
        return false;
    }

    /// <summary>Название размерности в родительном падеже и допустимые единицы.</summary>
    internal static string Describe(Dimension dimension)
    {
        var (genitive, units) = Dimensions[dimension];
        return $"{genitive} (допустимы {string.Join(", ", units.Select(known => known.Unit))})";
    }

    // Letters end the number, except an exponent followed by digits.
    [GeneratedRegex(@"^\s*(?<number>[^\s\p{L}%°]*(?:[eE][+\-−]?[0-9]+)?)\s*(?<unit>.*?)\s*$", RegexOptions.Singleline)]
    private static partial Regex Quantity();

    [GeneratedRegex(@"^[+\-−]?[0-9]+(?:[.,][0-9]+)?(?:[eE][+\-−]?[0-9]+)?\z")]
    private static partial Regex Number();
}
