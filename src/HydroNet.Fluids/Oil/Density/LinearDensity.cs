using CommunityToolkit.Diagnostics;
using HydroNet.Fluids.Oil.Abstractions;

namespace HydroNet.Fluids.Oil.Density;

/// <summary>
/// Линейная зависимость плотности от давления без температурного расширения.
/// При отсутствии <see cref="OilPassport.BulkModulus"/> нефть несжимаема.
/// </summary>
public sealed class LinearDensity : IOilDensityModel
{
    /// <inheritdoc />
    public (double Value, double Dp) Evaluate(OilPassport oil, double p, double t)
    {
        Guard.IsNotNull(oil);
        Guard.IsTrue(double.IsFinite(p) && p > 0, nameof(p));
        Guard.IsTrue(double.IsFinite(t) && t > 0, nameof(t));
        Guard.IsTrue(double.IsFinite(oil.Density) && oil.Density > 0, nameof(oil.Density));
        Guard.IsTrue(double.IsFinite(oil.ReferencePressure) && oil.ReferencePressure > 0, nameof(oil.ReferencePressure));

        if (oil.BulkModulus is not { } modulus)
            return (oil.Density, 0);

        Guard.IsTrue(double.IsFinite(modulus) && modulus > 0, nameof(oil.BulkModulus));
        var density = oil.Density * (1 + (p - oil.ReferencePressure) / modulus);
        var dp = oil.Density / modulus;
        Guard.IsTrue(double.IsFinite(dp) && dp > 0, nameof(oil.BulkModulus));
        Guard.IsTrue(double.IsFinite(density) && density > 0, nameof(p),
            "При заданном давлении линейная модель даёт недопустимую плотность.");
        return (density, dp);
    }
}
