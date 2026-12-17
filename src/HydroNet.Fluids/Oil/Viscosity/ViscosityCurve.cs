using CommunityToolkit.Diagnostics;
using HydroNet.Fluids.Oil.Abstractions;
using static HydroNet.Fluids.Oil.ViscosityData;

namespace HydroNet.Fluids.Oil.Viscosity;

/// <summary>
/// Температурная зависимость кинематической вязкости по <see cref="OilPassport.Viscosity"/>.
/// Вязкость отдельной партии не зависит от давления.
/// </summary>
public sealed class ViscosityCurve : IOilViscosityModel
{
    private const double T0 = 273.15;
    private const double T20 = 293.15;
    private const double T50 = 323.15;
    private const double Tolerance = 1e-4;

    /// <inheritdoc />
    public (double Value, double Dp) Evaluate(OilPassport oil, double p, double t)
    {
        Guard.IsNotNull(oil);
        Guard.IsTrue(IsPositive(p), nameof(p));
        Guard.IsTrue(IsPositive(t), nameof(t));
        var nu = oil.Viscosity switch
        {
            Constant constant => constant.Nu,
            Exponential curve => EvaluateExponential(curve, t),
            Table table => EvaluateTable(table, t),
            _ => throw new ArgumentException("Не заданы данные вязкости.", nameof(oil))
        };
        Guard.IsTrue(IsPositive(nu), nameof(oil.Viscosity), "Получена недопустимая вязкость.");
        return (nu, 0);
    }

    /// <summary>Восстанавливает закон Филонова — Рейнольдса по двум измерениям.</summary>
    /// <param name="t1">Температура первого измерения, К.</param>
    /// <param name="nu1">Кинематическая вязкость при <paramref name="t1"/>, м²/с.</param>
    /// <param name="t2">Температура второго измерения, К.</param>
    /// <param name="nu2">Кинематическая вязкость при <paramref name="t2"/>, м²/с.</param>
    /// <returns>Коэффициенты <see cref="Exponential"/> с первой точкой в качестве опорной.</returns>
    public static Exponential FromPoints(double t1, double nu1, double t2, double nu2)
    {
        Guard.IsTrue(IsPositive(t1), nameof(t1));
        Guard.IsTrue(IsPositive(t2) && t2 != t1, nameof(t2));
        Guard.IsTrue(IsPositive(nu1), nameof(nu1));
        Guard.IsTrue(IsPositive(nu2), nameof(nu2));
        var k = Math.Log(nu1 / nu2) / (t2 - t1);
        Guard.IsTrue(double.IsFinite(k) && k >= 0, nameof(nu2),
            "Температурный коэффициент должен быть конечным и неотрицательным.");
        return new Exponential(t1, nu1, k);
    }

    /// <summary>Масштабирует три значения <see cref="Table"/> по одному измерению вязкости.</summary>
    /// <param name="table">Исходная вискограмма.</param>
    /// <param name="t">Температура измерения, К.</param>
    /// <param name="nu">Измеренная кинематическая вязкость, м²/с.</param>
    /// <returns>Новая таблица с тем же отношением вязкостей в узлах.</returns>
    public static Table Adapt(Table table, double t, double nu)
    {
        Guard.IsNotNull(table);
        Guard.IsTrue(IsPositive(t), nameof(t));
        Guard.IsTrue(IsPositive(nu), nameof(nu));
        var scale = nu / EvaluateTable(table, t);
        var adapted = new Table(table.Nu0 * scale, table.Nu20 * scale, table.Nu50 * scale);
        ValidateTable(adapted);
        return adapted;
    }

    private static double EvaluateExponential(Exponential curve, double t)
    {
        Guard.IsTrue(IsPositive(curve.T0) && IsPositive(curve.Nu0), nameof(curve));
        Guard.IsTrue(double.IsFinite(curve.K) && curve.K >= 0, nameof(curve.K));
        return curve.Nu0 * Math.Exp(-curve.K * (t - curve.T0));
    }

    private static double EvaluateTable(Table table, double t)
    {
        ValidateTable(table);
        var ratio = table.Nu20 / table.Nu50;
        if (Math.Abs(table.Nu50 / table.Nu0 - 1) < Tolerance && Math.Abs(ratio - 1) < Tolerance)
            return table.Nu0;

        var log0To20 = Math.Log(table.Nu0 / table.Nu20);
        var log20To50 = Math.Log(ratio);
        Guard.IsTrue(IsPositive(log0To20) && IsPositive(log20To50), nameof(table),
            "Вне допуска постоянной вязкости значения должны строго убывать с температурой.");

        var k = log0To20 / (T20 - T0);
        var a = (T50 - T20) / (T20 - T0) * log0To20 / log20To50;
        if (Math.Abs(a - 1) < Tolerance)
            return table.Nu20 * Math.Exp(-k * (t - T20));

        // Фогель — Фульчер — Тамман. Вычисляем (a − 1)(T − θ) без округления θ до края таблицы.
        // Знаменатель положителен между узлами и меняет знак при переходе через полюс.
        var denominator = (T50 - t) + a * (t - T0);
        Guard.IsTrue(IsPositive(denominator), nameof(t),
            "Температура должна находиться по ту же сторону полюса, что и узлы вискограммы.");

        // Разность показателей при T и T20 не требует вычислять ν∞, теряющую точность при a ≈ 1.
        var exponent = k * (T20 - t) * (T50 - T0) / denominator;
        return table.Nu20 * Math.Exp(exponent);
    }

    private static void ValidateTable(Table table) =>
        Guard.IsTrue(IsPositive(table.Nu0) && IsPositive(table.Nu20) && IsPositive(table.Nu50),
            nameof(table), "Табличные вязкости должны быть конечными и положительными.");

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;
}
