namespace HydroNet.Models.Pipes;

/// <summary>Коэффициент сопротивления Дарси с турбулентной формулой Исаева и переходом Данлопа.</summary>
internal static class PipeHydraulicResistance
{
    private const double LaminarLimit = 2000.0;
    private const double TurbulentLimit = 4000.0;

    /// <summary>
    /// Величины, зависящие только от относительной шероховатости: слагаемое шероховатости формулы Исаева и λ,
    /// dλ/d|Re| на правой границе перехода. Значения λ те же, что у
    /// <see cref="Evaluate(double, double)"/>, побитово.
    /// </summary>
    internal readonly record struct Prepared(double RoughnessTerm, double RightValue, double RightDerivative);

    /// <summary>Готовит величины для относительной шероховатости за O(1); один степенной и один логарифм.</summary>
    internal static Prepared Prepare(double relativeRoughness)
    {
        var roughnessTerm = RoughnessTerm(relativeRoughness);
        var (value, derivative) = EvaluateIsaev(TurbulentLimit, roughnessTerm);
        return new Prepared(roughnessTerm, value, derivative);
    }

    // Возвращает λ и dλ/d|Re|. Отсечка |Re| = 1 соответствует модели Южанина.
    internal static (double Value, double Derivative) Evaluate(double reynolds, double relativeRoughness)
    {
        if (reynolds < LaminarLimit)
            return EvaluateLaminar(reynolds);

        var roughnessTerm = RoughnessTerm(relativeRoughness);
        if (reynolds >= TurbulentLimit)
            return EvaluateIsaev(reynolds, roughnessTerm);

        return EvaluateDunlop(reynolds, EvaluateIsaev(TurbulentLimit, roughnessTerm));
    }

    /// <summary>То же, что <see cref="Evaluate(double, double)"/>, с подготовленными величинами шероховатости.</summary>
    internal static (double Value, double Derivative) Evaluate(double reynolds, in Prepared prepared)
    {
        if (reynolds < LaminarLimit)
            return EvaluateLaminar(reynolds);

        if (reynolds >= TurbulentLimit)
            return EvaluateIsaev(reynolds, prepared.RoughnessTerm);

        return EvaluateDunlop(reynolds, (prepared.RightValue, prepared.RightDerivative));
    }

    private static (double Value, double Derivative) EvaluateLaminar(double reynolds) =>
        reynolds < 1.0 ? (64.0, 0.0) : (64.0 / reynolds, -64.0 / (reynolds * reynolds));

    private static double RoughnessTerm(double relativeRoughness) => Math.Pow(relativeRoughness / 3.7, 1.1);

    private static (double Value, double Derivative) EvaluateIsaev(double reynolds, double roughnessTerm)
    {
        var logarithmArgument = 6.8 / reynolds + roughnessTerm;
        var denominator = -1.8 * Math.Log10(logarithmArgument);
        var denominatorDerivative = 1.8 * 6.8 / (logarithmArgument * Math.Log(10.0) * reynolds * reynolds);
        var lambda = 1.0 / (denominator * denominator);
        var derivative = -2.0 * lambda * denominatorDerivative / denominator;
        return (lambda, derivative);
    }

    private static (double Value, double Derivative) EvaluateDunlop(double reynolds,
        (double Value, double Derivative) right)
    {
        // Кубический полином Эрмита согласует значения и наклоны обеих ветвей.
        const double width = TurbulentLimit - LaminarLimit;
        var t = (reynolds - LaminarLimit) / width;
        var leftValue = 64.0 / LaminarLimit;
        var leftSlope = -64.0 / (LaminarLimit * LaminarLimit) * width;
        var (rightValue, rightDerivative) = right;
        var rightSlope = rightDerivative * width;

        var cubic = 2.0 * (leftValue - rightValue) + leftSlope + rightSlope;
        var quadratic = 3.0 * (rightValue - leftValue) - 2.0 * leftSlope - rightSlope;

        var value = leftValue + t * (leftSlope + t * (quadratic + t * cubic));
        var derivative = (leftSlope + t * (2.0 * quadratic + 3.0 * t * cubic)) / width;
        return (value, derivative);
    }
}
