using System.Runtime.CompilerServices;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Models.Pipes;

namespace HydroNet.Models.Laws;

/// <summary>Невязки стационарных законов дуг в Па и их аналитические производные.</summary>
/// <remarks>
/// dp — давление начала минус давление конца, Па. Массовый расход g в кг/с положителен
/// от начала к концу. Свойства среды заданы при среднем абсолютном
/// давлении концов. Производная по расходу измеряется в Па·с/кг.
/// </remarks>
internal static class MassFlowLaws
{
    private const double Gravity = 9.81;
    private const double SecondsPerHour = 3600;

    /// <summary>
    /// Труба с замороженными свойствами <paramref name="oil"/>: невязка как у
    /// <see cref="Pipe(double, double, in FluidProperties, double, double, double, double, double)"/>, производные по давлениям
    /// концов 1 и −1, потому что свойства от давления не зависят.
    /// </summary>
    internal static ArcParameters FrozenPipe(double dp, double g, in FluidProperties oil, double d, double length,
        double roughness, double dz, double multiplier)
    {
        var law = Pipe(dp, g, in oil, d, length, roughness, dz, multiplier);
        return new ArcParameters(law.Factor, 1, -1, law.FlowRateDerivative);
    }

    /// <summary>Труба с размерами в м и перепадом высоты dz от начала к концу, м.</summary>
    internal static ArcParameters Pipe(double dp, double g, in FluidProperties oil, double d, double length,
        double roughness, double dz, double multiplier)
    {
        var density = oil.Density.Value;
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
            var pressureDerivative = -hydrostatic * oil.Density.PressureDerivative / density
                                     - slope * g * oil.KinematicViscosityPressureDerivative / viscosity;
            return Equation(dp - hydrostatic - slope * g, pressureDerivative, -slope);
        }

        var (lambda, derivative) = PipeHydraulicResistance.Evaluate(reynolds, roughness / d);
        var (residual, dynamicPressure, reTerm, flowDerivative) =
            PipeFriction(dp, velocity, reynolds, lambda, derivative, density, area, scale, hydrostatic);

        // При заданном G величина ρu|u| пропорциональна 1/ρ, а Re — 1/(ρν).
        var densityTerm = (dynamicPressure * (lambda + reTerm) - hydrostatic)
                          * oil.Density.PressureDerivative / density;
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

    /// <summary>
    /// Наибольшее отличие e сглаженных законов задвижки и насоса от квадратичных, Па на элемент.
    /// </summary>
    // A quadratic law has no slope at rest, so its Newton conductance 1/|F_G| is unbounded near zero flow and makes the
    // nodal matrix singular next to soft arcs. 0.3 .. 1e-3 Pa keep the scaling bench regular, 1e-5 Pa does not.
    internal const double SmoothingPressure = 0.01;

    /// <summary>Задвижка с диаметром прохода d в м и безразмерным коэффициентом сопротивления loss.</summary>
    /// <remarks>
    /// Потери √k·G·√(k·G² + 2e), k = ξ/(2ρA²): нечётны, строго растут и превышают k·G² не больше чем на
    /// <see cref="SmoothingPressure"/>.
    /// </remarks>
    internal static ArcParameters Valve(double dp, double g, in FluidDensity oil, double d, double loss)
    {
        var density = oil.Value;
        var area = Math.PI * d * d / 4;
        // u = √k·G, so that the loss is u·√(u² + 2e).
        var rootCoefficient = Math.Sqrt(loss / (2 * density)) / area;
        var u = rootCoefficient * g;
        var root = Math.Sqrt(u * u + 2 * SmoothingPressure);
        var slope = (u * u + SmoothingPressure) / root;
        var pressureDerivative = u * slope * oil.PressureDerivative / density;
        return Equation(dp - u * root, pressureDerivative, -2 * rootCoefficient * slope);
    }

    /// <summary>
    /// Насос с множителем оборотов и подрезки speed. Напор в м и его производная по рабочему
    /// объёмному расходу при номинальных оборотах в м³/ч вычисляются за O(n) для n коэффициентов.
    /// </summary>
    /// <remarks>
    /// Характеристика нечётна относительно напора при нулевом расходе, поэтому падающая при q &gt; 0 падает и при
    /// q &lt; 0. При q &gt; 0 она отличается от полинома не больше чем на <see cref="SmoothingPressure"/>.
    /// </remarks>
    internal static ArcParameters Pump(double dp, double g, in FluidDensity oil, double speed,
        IReadOnlyList<double> coefficients)
    {
        var density = oil.Value;
        var flow = g / density / speed * SecondsPerHour;
        var scale = Gravity * speed * speed;
        var (head, derivative) = PumpHead(flow, SmoothingPressure / (density * scale), coefficients);

        // The dependence of the smoothing width on the density is dropped: it adds about 1e-11 to a derivative of 1.
        var pressureDerivative = scale * (head - flow * derivative) * oil.PressureDerivative;
        var flowDerivative = Gravity * speed * SecondsPerHour * derivative;
        return Equation(dp + density * scale * head, pressureDerivative, flowDerivative);
    }

    // H(q) = c0 + c1·q + c2·q·√(q² + q0²) + Σ cn·q·|q|^(n−1), n ≥ 3; q0 bounds the smoothing error by the given head.
    private static (double Head, double Derivative) PumpHead(double flow, double smoothing,
        IReadOnlyList<double> coefficients)
    {
        var head = coefficients[0];
        var derivative = 0.0;
        var hasSlopeAtRest = false;
        if (coefficients.Count > 1)
        {
            hasSlopeAtRest = coefficients[1] != 0;
            head += coefficients[1] * flow;
            derivative = coefficients[1];
        }

        if (coefficients.Count > 2 && coefficients[2] is var quadratic && quadratic != 0)
        {
            hasSlopeAtRest = true;
            var halfWidth = smoothing / Math.Abs(quadratic); // q0² / 2
            var root = Math.Sqrt(flow * flow + 2 * halfWidth);
            head += quadratic * flow * root;
            derivative += 2 * quadratic * (flow * flow + halfWidth) / root;
        }

        var magnitude = Math.Abs(flow);
        var power = magnitude * magnitude;
        for (var index = 3; index < coefficients.Count; index++, power *= magnitude)
        {
            var coefficient = coefficients[index];
            head += coefficient * flow * power;
            derivative += index * coefficient * power;
            if (hasSlopeAtRest || coefficient == 0)
                continue;

            // Without the lower terms the law is flat at rest: a term bounded by the smoothing head gives it a slope.
            var width = Math.Pow(smoothing / Math.Abs(coefficient), 1.0 / index);
            var square = flow * flow + width * width;
            var bounded = Math.CopySign(smoothing, coefficient) / Math.Sqrt(square);
            head += bounded * flow;
            derivative += bounded * width * width / square;
            hasSlopeAtRest = true;
        }

        return (head, derivative);
    }

    private static ArcParameters Equation(double residual, double meanPressureDerivative, double flowDerivative)
    {
        var correction = meanPressureDerivative / 2;
        return new ArcParameters(residual, 1 + correction, -1 + correction, flowDerivative);
    }
}
