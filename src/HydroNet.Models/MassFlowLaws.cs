using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Невязки стационарных законов дуг в Па и их аналитические производные.</summary>
/// <remarks>
/// dp — давление начала минус давление конца, Па. Массовый расход g в кг/с положителен
/// от начала к концу. Свойства <see cref="IFluidState"/> заданы при среднем абсолютном
/// давлении концов. Производная по расходу измеряется в Па·с/кг.
/// </remarks>
internal static class MassFlowLaws
{
    private const double Gravity = 9.81;
    private const double SecondsPerHour = 3600;

    /// <summary>
    /// Труба с замороженными свойствами <paramref name="oil"/>: невязка как у
    /// <see cref="Pipe(double, double, IFluidState, double, double, double, double, double)"/>, производные по давлениям
    /// концов 1 и −1, потому что свойства от давления не зависят.
    /// </summary>
    internal static ArcParameters FrozenPipe(double dp, double g, IFluidState oil, double d, double length,
        double roughness, double dz, double multiplier)
    {
        var law = Pipe(dp, g, oil, d, length, roughness, dz, multiplier);
        return new ArcParameters(law.Factor, 1, -1, law.FlowRateDerivative);
    }

    /// <summary>Труба с размерами в м и перепадом высоты dz от начала к концу, м.</summary>
    internal static ArcParameters Pipe(double dp, double g, IFluidState oil, double d, double length,
        double roughness, double dz, double multiplier)
    {
        var density = oil.Density;
        var viscosity = oil.KinematicViscosity;
        var area = Math.PI * d * d / 4;
        var velocity = g / (density * area);
        var reynolds = Math.Abs(velocity) * d / viscosity;
        var (lambda, derivative) = PipeHydraulicResistance.Evaluate(reynolds, roughness / d);
        var scale = multiplier * length / (2 * d);
        var dynamicPressure = scale * density * velocity * Math.Abs(velocity);
        var hydrostatic = density * Gravity * dz;
        var residual = dp - hydrostatic - dynamicPressure * lambda;

        // При заданном G величина ρu|u| пропорциональна 1/ρ, а Re — 1/(ρν).
        var reTerm = reynolds * derivative;
        var densityTerm = (dynamicPressure * (lambda + reTerm) - hydrostatic)
                          * oil.DensityPressureDerivative / density;
        var viscosityTerm = dynamicPressure * reTerm * oil.KinematicViscosityPressureDerivative / viscosity;
        var flowDerivative = -scale * Math.Abs(velocity) / area * (2 * lambda + reTerm);
        return Equation(residual, densityTerm + viscosityTerm, flowDerivative);
    }

    /// <summary>Задвижка с диаметром прохода d в м и безразмерным коэффициентом сопротивления loss.</summary>
    internal static ArcParameters Valve(double dp, double g, IFluidState oil, double d, double loss)
    {
        var density = oil.Density;
        var area = Math.PI * d * d / 4;
        var velocity = g / (density * area);
        var pressureLoss = loss * density * velocity * Math.Abs(velocity) / 2;
        var pressureDerivative = pressureLoss * oil.DensityPressureDerivative / density;
        return Equation(dp - pressureLoss, pressureDerivative, -loss * Math.Abs(velocity) / area);
    }

    /// <summary>
    /// Насос с множителем оборотов и подрезки speed. Напор в м и его производная по рабочему
    /// объёмному расходу при номинальных оборотах в м³/ч вычисляются за O(n) для n коэффициентов.
    /// </summary>
    internal static ArcParameters Pump(double dp, double g, IFluidState oil, double speed,
        IReadOnlyList<double> coefficients)
    {
        var density = oil.Density;
        var flow = g / density / speed * SecondsPerHour;
        var head = coefficients[^1];
        var derivative = 0.0;
        for (var index = coefficients.Count - 2; index >= 0; index--)
        {
            derivative = derivative * flow + head;
            head = head * flow + coefficients[index];
        }

        var scale = Gravity * speed * speed;
        var pressureRise = density * scale * head;
        var pressureDerivative = scale * (head - flow * derivative) * oil.DensityPressureDerivative;
        var flowDerivative = Gravity * speed * SecondsPerHour * derivative;
        return Equation(dp + pressureRise, pressureDerivative, flowDerivative);
    }

    private static ArcParameters Equation(double residual, double meanPressureDerivative, double flowDerivative)
    {
        var correction = meanPressureDerivative / 2;
        return new ArcParameters(residual, 1 + correction, -1 + correction, flowDerivative);
    }
}
