namespace HydroNet.Models;

/// <summary>Коэффициент сопротивления Дарси с турбулентной формулой Исаева и переходом Данлопа.</summary>
internal static class PipeHydraulicResistance
{
    private const double LaminarLimit = 2000.0;
    private const double TurbulentLimit = 4000.0;

    // Возвращает λ и dλ/d|Re|. Отсечка |Re| = 1 соответствует модели Южанина.
    internal static (double Value, double Derivative) Evaluate(double reynolds, double relativeRoughness)
    {
        if (reynolds < 1.0)
            return (64.0, 0.0);

        if (reynolds < LaminarLimit)
            return (64.0 / reynolds, -64.0 / (reynolds * reynolds));

        if (reynolds >= TurbulentLimit)
            return EvaluateIsaev(reynolds, relativeRoughness);

        return EvaluateDunlop(reynolds, relativeRoughness);
    }

    private static (double Value, double Derivative) EvaluateIsaev(double reynolds, double relativeRoughness)
    {
        var logarithmArgument = 6.8 / reynolds + Math.Pow(relativeRoughness / 3.7, 1.1);
        var denominator = -1.8 * Math.Log10(logarithmArgument);
        var denominatorDerivative = 1.8 * 6.8 / (logarithmArgument * Math.Log(10.0) * reynolds * reynolds);
        var lambda = 1.0 / (denominator * denominator);
        var derivative = -2.0 * lambda * denominatorDerivative / denominator;
        return (lambda, derivative);
    }

    private static (double Value, double Derivative) EvaluateDunlop(double reynolds, double relativeRoughness)
    {
        // Кубический полином Эрмита согласует значения и наклоны обеих ветвей.
        const double width = TurbulentLimit - LaminarLimit;
        var t = (reynolds - LaminarLimit) / width;
        var leftValue = 64.0 / LaminarLimit;
        var leftSlope = -64.0 / (LaminarLimit * LaminarLimit) * width;
        var (rightValue, rightDerivative) = EvaluateIsaev(TurbulentLimit, relativeRoughness);
        var rightSlope = rightDerivative * width;

        var cubic = 2.0 * (leftValue - rightValue) + leftSlope + rightSlope;
        var quadratic = 3.0 * (rightValue - leftValue) - 2.0 * leftSlope - rightSlope;

        var value = leftValue + t * (leftSlope + t * (quadratic + t * cubic));
        var derivative = (leftSlope + t * (2.0 * quadratic + 3.0 * t * cubic)) / width;
        return (value, derivative);
    }
}
