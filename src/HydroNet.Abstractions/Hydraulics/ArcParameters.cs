using HydroNet.Abstractions.Models;

namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Невязка и частные производные стационарного уравнения дуги.</summary>
/// <param name="Factor">Невязка уравнения дуги, Па.</param>
/// <param name="InletPressureDerivative">Производная невязки по давлению в начале дуги.</param>
/// <param name="OutletPressureDerivative">Производная невязки по давлению в конце дуги.</param>
/// <param name="FlowRateDerivative">
/// Производная невязки по <see cref="Flow.MassFlowRate"/>
/// от начала к концу, Па·с/кг.
/// </param>
public readonly record struct ArcParameters(
    double Factor,
    double InletPressureDerivative,
    double OutletPressureDerivative,
    double FlowRateDerivative);
