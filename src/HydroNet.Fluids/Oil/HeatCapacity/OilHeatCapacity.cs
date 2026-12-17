using CommunityToolkit.Diagnostics;
using HydroNet.Fluids.Oil.Abstractions;

namespace HydroNet.Fluids.Oil.HeatCapacity;

/// <summary>
/// Использует постоянную <see cref="OilPassport.HeatCapacity"/> или формулу Крэга
/// с паспортной плотностью <see cref="OilPassport.Density"/>.
/// </summary>
public sealed class OilHeatCapacity : IOilHeatCapacityModel
{
    /// <inheritdoc />
    public (double A, double B) Coefficients(OilPassport oil)
    {
        Guard.IsNotNull(oil);
        if (oil.HeatCapacity is { } capacity)
        {
            Guard.IsTrue(double.IsFinite(capacity) && capacity > 0, nameof(oil.HeatCapacity));
            return (capacity, 0);
        }

        Guard.IsTrue(double.IsFinite(oil.Density) && oil.Density > 0, nameof(oil.Density));
        var factor = 31.56 / Math.Sqrt(oil.Density);
        return (762 * factor, 3.39 * factor);
    }
}
