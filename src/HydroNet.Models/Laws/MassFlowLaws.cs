using System.Runtime.CompilerServices;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Pipes;

namespace HydroNet.Models.Laws;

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
        var area = PipeArea(d);
        var (velocity, reynolds) = PipeKinematics(g, density, viscosity, d, area);
        var scale = PipeScale(d, length, multiplier);
        var hydrostatic = Hydrostatic(density, dz);
        if (reynolds < 1)
        {
            // Hagen–Poiseuille: linear in G, so the slope stays finite at rest. At a given mass flow the loss is
            // proportional to the kinematic viscosity and does not depend on the density.
            var slope = LaminarSlope(scale, viscosity, d, area);
            var pressureDerivative = -hydrostatic * oil.DensityPressureDerivative / density
                                     - slope * g * oil.KinematicViscosityPressureDerivative / viscosity;
            return Equation(dp - hydrostatic - slope * g, pressureDerivative, -slope);
        }

        var (lambda, derivative) = PipeHydraulicResistance.Evaluate(reynolds, roughness / d);
        var (residual, dynamicPressure, reTerm, flowDerivative) =
            PipeFriction(dp, velocity, reynolds, lambda, derivative, density, area, scale, hydrostatic);

        // При заданном G величина ρu|u| пропорциональна 1/ρ, а Re — 1/(ρν).
        var densityTerm = (dynamicPressure * (lambda + reTerm) - hydrostatic)
                          * oil.DensityPressureDerivative / density;
        var viscosityTerm = dynamicPressure * reTerm * oil.KinematicViscosityPressureDerivative / viscosity;
        return Equation(residual, densityTerm + viscosityTerm, flowDerivative);
    }

    // The pieces of the pipe law shared with FrozenPipeFriction: the same operations in the same order give the
    // same bits whether the constants are computed per call or once per segment.
    internal static double PipeArea(double d) => Math.PI * d * d / 4;

    internal static double PipeScale(double d, double length, double multiplier) => multiplier * length / (2 * d);

    /// <summary>Наклон потерь по закону Пуазейля, Па·с/кг.</summary>
    internal static double LaminarSlope(double scale, double viscosity, double d, double area) =>
        64 * scale * viscosity / (d * area);

    internal static double Hydrostatic(double density, double dz) => density * Gravity * dz;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (double Velocity, double Reynolds) PipeKinematics(double g, double density, double viscosity,
        double d, double area)
    {
        var velocity = g / (density * area);
        return (velocity, Math.Abs(velocity) * d / viscosity);
    }

    /// <summary>Невязка при перепаде dp, Па, динамическое давление, Re·dλ/dRe и производная по расходу, Па·с/кг.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (double Residual, double DynamicPressure, double ReTerm, double FlowDerivative) PipeFriction(
        double dp, double velocity, double reynolds, double lambda, double derivative, double density, double area,
        double scale, double hydrostatic)
    {
        var dynamicPressure = scale * density * velocity * Math.Abs(velocity);
        var residual = dp - hydrostatic - dynamicPressure * lambda;
        var reTerm = reynolds * derivative;
        var flowDerivative = -scale * Math.Abs(velocity) / area * (2 * lambda + reTerm);
        return (residual, dynamicPressure, reTerm, flowDerivative);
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
