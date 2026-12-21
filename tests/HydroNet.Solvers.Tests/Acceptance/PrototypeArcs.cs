using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;

namespace HydroNet.Solvers.Tests.Acceptance;

/// <summary>
/// Prototype pump (net_transient.Pump): F = p_in − p_out + h0 − k·G|G| − kl·G, Pa and kg/s, so the acceptance
/// scenarios keep the laws of the prototype.
/// </summary>
internal sealed class PrototypePump(long id, double zeroFlowRise, double quadratic, double linear = 50)
    : IArcModel, IHydraulicSolver
{
    /// <summary>Pressure rise at zero flow h0, Pa.</summary>
    public double ZeroFlowRise { get; set; } = zeroFlowRise;

    public long Id { get; } = id;
    public Flow InletFlow { get; set; }
    public Flow OutletFlow { get; set; }
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    public ArcParameters SolveHydraulic()
    {
        var g = InletFlow.MassFlowRate;
        return new ArcParameters(InletFlow.Pressure - OutletFlow.Pressure + ZeroFlowRise - quadratic * g * Math.Abs(g)
                                 - linear * g, 1, -1, -2 * quadratic * Math.Abs(g) - linear);
    }
}

/// <summary>
/// Prototype valve (net_transient.Valve): F = a²(p_in − p_out) − ζ·G·√(G² + ε²), Pa and kg/s; at a = 0 the flow is
/// zero and the pressure difference free.
/// </summary>
internal sealed class PrototypeValve(long id, double loss, double smoothing = 0.5) : IArcModel, IHydraulicSolver
{
    /// <summary>Opening a, 0 to 1.</summary>
    public double Opening { get; set; } = 1;

    public long Id { get; } = id;
    public Flow InletFlow { get; set; }
    public Flow OutletFlow { get; set; }
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    public ArcParameters SolveHydraulic()
    {
        var g = InletFlow.MassFlowRate;
        var square = Opening * Opening;
        var root = Math.Sqrt(g * g + smoothing * smoothing);
        return new ArcParameters(square * (InletFlow.Pressure - OutletFlow.Pressure) - loss * g * root, square,
            -square, -loss * (2 * g * g + smoothing * smoothing) / root);
    }
}
