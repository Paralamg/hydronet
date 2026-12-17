using HydroNet.Abstractions.Models;

namespace HydroNet.Abstractions.Solvers;

/// <summary>Невязка и частные производные стационарного уравнения дуги.</summary>
/// <param name="Factor">Невязка уравнения дуги, Па.</param>
/// <param name="InletPressureDerivative">Производная невязки по давлению в начале дуги.</param>
/// <param name="OutletPressureDerivative">Производная невязки по давлению в конце дуги.</param>
/// <param name="FlowRateDerivative">
/// Производная невязки по <see cref="HydraulicFlow.StandardVolumetricFlowRate"/>
/// от начала к концу, Па·с/м³.
/// </param>
public readonly record struct ArcParameters(
    double Factor,
    double InletPressureDerivative,
    double OutletPressureDerivative,
    double FlowRateDerivative);
