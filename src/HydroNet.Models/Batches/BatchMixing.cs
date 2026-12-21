using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models.Batches;

internal static class BatchMixing
{
    internal static WaveFluid Blend(IFluidPropertiesModel model, IEnumerable<WaveBatch> parts, bool byEnthalpy)
    {
        using var batches = parts.GetEnumerator();
        Guard.IsTrue(batches.MoveNext(), nameof(parts));
        var first = batches.Current;
        if (!batches.MoveNext())
            return first.Fluid;

        var mass = new Sum();
        var thermal = new Sum();
        var totals = new Dictionary<long, Sum>();
        Accumulate(first);
        do
        {
            Accumulate(batches.Current);
        } while (batches.MoveNext());

        var mixture = model.CreateMixture(totals.ToDictionary(pair => pair.Key, pair => pair.Value.Value / mass.Value));
        var average = thermal.Value / mass.Value;
        return new WaveFluid(mixture, byEnthalpy ? model.Temperature(mixture, average) : average);

        void Accumulate(WaveBatch part)
        {
            mass.Add(part.Mass);
            double temperature = part.Fluid.Temperature;
            double thermalValue = byEnthalpy
                ? model.CreateState(part.Fluid.Mixture, StandardConditions.Pressure, temperature).SpecificEnthalpy
                : temperature;
            thermal.Add(part.Mass * thermalValue);
            foreach (var (id, fraction) in part.Fluid.Mixture.Fractions)
            {
                totals.TryGetValue(id, out var component);
                component.Add(part.Mass * fraction);
                totals[id] = component;
            }
        }
    }

    internal struct Sum
    {
        private double _sum;
        private double _correction;

        internal readonly double Value => _sum + _correction;

        internal void Subtract(Sum other)
        {
            Add(-other._sum);
            Add(-other._correction);
        }

        internal void Add(double value)
        {
            double next = _sum + value;
            _correction += Math.Abs(_sum) >= Math.Abs(value)
                ? (_sum - next) + value
                : (value - next) + _sum;
            _sum = next;
        }
    }
}
