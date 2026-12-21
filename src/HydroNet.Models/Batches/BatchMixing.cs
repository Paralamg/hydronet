using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Waves;

namespace HydroNet.Models.Batches;

internal static class BatchMixing
{
    internal static WaveFluid Blend(IFluidPropertiesModel model, IReadOnlyList<WaveBatch> parts)
    {
        Guard.IsGreaterThan(parts.Count, 0, nameof(parts));
        if (parts.Count == 1)
            return parts[0].Fluid;

        var blend = new Accumulator();
        foreach (var part in parts)
            blend.Add(part.Fluid, part.Mass, part.Fluid.Temperature);
        return blend.Finish(model, byEnthalpy: false);
    }

    internal static WaveFluid BlendCell(IFluidPropertiesModel model, BatchQueue queue,
        List<(int Index, double Mass)> parts)
    {
        Guard.IsGreaterThan(parts.Count, 0, nameof(parts));
        if (parts.Count == 1)
            return queue.FluidAt(parts[0].Index);

        var blend = new Accumulator();
        foreach (var (index, mass) in parts)
            blend.Add(queue.FluidAt(index), mass, queue.SpecificEnthalpy(index, model));
        return blend.Finish(model, byEnthalpy: true);
    }

    private sealed class Accumulator
    {
        private Sum _mass;
        private Sum _thermal;
        private readonly Dictionary<long, Sum> _totals = [];

        public void Add(WaveFluid fluid, double mass, double thermalValue)
        {
            _mass.Add(mass);
            _thermal.Add(mass * thermalValue);
            foreach (var (id, fraction) in fluid.Mixture.Fractions)
            {
                _totals.TryGetValue(id, out var component);
                component.Add(mass * fraction);
                _totals[id] = component;
            }
        }

        public WaveFluid Finish(IFluidPropertiesModel model, bool byEnthalpy)
        {
            var mixture = model.CreateMixture(_totals.ToDictionary(pair => pair.Key, pair => pair.Value.Value / _mass.Value));
            var average = _thermal.Value / _mass.Value;
            return new WaveFluid(mixture, byEnthalpy ? model.Temperature(mixture, average) : average);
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
