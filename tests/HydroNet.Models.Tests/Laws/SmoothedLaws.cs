namespace HydroNet.Models.Tests.Laws;

/// <summary>Independent closed forms of the smoothed valve law √k·G·√(k·G² + 2e) for expected values.</summary>
internal static class SmoothedLaws
{
    /// <summary>Largest excess e of the smoothed loss over k·G², Pa.</summary>
    internal const double Smoothing = 0.01;

    /// <summary>Coefficient k of the quadratic loss k·G|G| of a valve, Pa·s²/kg².</summary>
    internal static double ValveCoefficient(double resistance, double diameter, double density)
    {
        var area = Math.PI * diameter * diameter / 4;
        return resistance / (2 * density * area * area);
    }

    /// <summary>Mass flow through a valve at the given pressure drop, kg/s.</summary>
    // k·G² = √(e² + Δp²) − e, written without the cancellation at a small drop.
    internal static double ValveFlow(double drop, double k) =>
        drop / Math.Sqrt((Math.Sqrt(Smoothing * Smoothing + drop * drop) + Smoothing) * k);
}
