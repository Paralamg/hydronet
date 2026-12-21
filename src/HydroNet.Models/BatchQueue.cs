using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

internal sealed class BatchQueue
{
    private readonly IFluidPropertiesModel _model;
    private readonly BatchTolerance _tolerance;
    private WaveBatch?[] _buffer;
    private int _head;
    private int _count;
    private BatchMixing.Sum _mass;

    internal BatchQueue(IFluidPropertiesModel model, BatchTolerance tolerance, IReadOnlyList<WaveBatch> initial)
    {
        Guard.IsNotNull(model);
        Guard.IsNotNull(tolerance);
        Guard.IsNotNull(initial);
        Guard.IsTrue(double.IsFinite(tolerance.Fraction) && tolerance.Fraction >= 0, nameof(tolerance));
        Guard.IsTrue(double.IsFinite(tolerance.Temperature) && tolerance.Temperature >= 0, nameof(tolerance));
        _model = model;
        _tolerance = tolerance;
        _buffer = new WaveBatch?[Math.Max(4, initial.Count)];
        foreach (var batch in initial)
        {
            Validate(batch);
            _buffer[_count++] = batch;
            _mass.Add(batch.Mass);
        }
        Guard.IsTrue(double.IsFinite(Mass), nameof(initial));
    }

    private BatchQueue(BatchQueue source)
    {
        _model = source._model;
        _tolerance = source._tolerance;
        _count = source._count;
        _mass = source._mass;
        _buffer = source.Snapshot(Math.Max(4, _count));
    }

    internal double Mass => _mass.Value;
    internal IReadOnlyList<WaveBatch> Items => Array.AsReadOnly(Snapshot(_count));

    internal WaveFluid? Take(bool start, double mass)
    {
        Guard.IsTrue(double.IsFinite(mass) && mass >= 0, nameof(mass));
        if (mass > Mass)
            throw new InvalidOperationException("Запрошенная масса превышает запас партий в трубе.");
        if (mass == 0)
            return null;

        var first = _buffer[EndIndex(start, 0)]!;
        bool takeAll = mass == Mass;
        if (!takeAll && mass <= first.Mass)
        {
            Remove(start, 0, first, mass);
            return first.Fluid;
        }

        int touched = 0;
        var taken = new BatchMixing.Sum();
        double remaining = mass;
        var parts = new List<WaveBatch>();
        while (touched < _count && (takeAll || remaining > 0))
        {
            var batch = _buffer[EndIndex(start, touched++)]!;
            var part = takeAll || batch.Mass <= remaining ? batch : batch with { Mass = remaining };
            parts.Add(part);
            taken.Add(part.Mass);
            remaining = mass - taken.Value;
        }

        var fluid = BatchMixing.Blend(_model, parts, byEnthalpy: false);
        var last = _buffer[EndIndex(start, touched - 1)]!;
        Remove(start, touched - 1, last, parts[^1].Mass);
        return fluid;
    }

    internal void Add(bool start, WaveBatch batch)
    {
        Validate(batch);
        var mass = _mass;
        mass.Add(batch.Mass);
        Guard.IsTrue(double.IsFinite(mass.Value), nameof(batch));

        if (_count > 0)
        {
            int index = EndIndex(start, 0);
            var neighbor = _buffer[index]!;
            double fractionDifference = FractionDifference(neighbor.Fluid.Mixture, batch.Fluid.Mixture);
            double temperatureDifference = Math.Abs(neighbor.Fluid.Temperature - batch.Fluid.Temperature);
            if (fractionDifference <= _tolerance.Fraction && temperatureDifference <= _tolerance.Temperature)
            {
                var fluid = fractionDifference == 0 && temperatureDifference == 0
                    ? neighbor.Fluid
                    : BatchMixing.Blend(_model, [neighbor, batch], byEnthalpy: false);
                var mergedMass = neighbor.Mass + batch.Mass;
                _buffer[index] = new WaveBatch(fluid, mergedMass);
                _mass.Add(-neighbor.Mass);
                _mass.Add(mergedMass);
                return;
            }
        }

        if (_count == _buffer.Length)
        {
            _buffer = Snapshot(checked(2 * _buffer.Length));
            _head = 0;
        }
        if (start)
            _head = (_head + _buffer.Length - 1) % _buffer.Length;
        _buffer[start ? _head : Index(_count)] = batch;
        _count++;
        _mass = mass;
    }

    internal BatchQueue Copy() => new(this);

    private int Index(int offset) => (_head + offset) % _buffer.Length;
    private int EndIndex(bool start, int offset) => Index(start ? offset : _count - 1 - offset);

    private WaveBatch[] Snapshot(int capacity)
    {
        var snapshot = new WaveBatch[capacity];
        for (int offset = 0; offset < _count; offset++)
            snapshot[offset] = _buffer[Index(offset)]!;
        return snapshot;
    }

    private void Remove(bool start, int wholeBeforeLast, WaveBatch last, double fromLast)
    {
        for (int offset = 0; offset < wholeBeforeLast; offset++)
        {
            int index = EndIndex(start, offset);
            _mass.Add(-_buffer[index]!.Mass);
            _buffer[index] = null;
        }

        int lastIndex = EndIndex(start, wholeBeforeLast);
        bool removeLast = fromLast == last.Mass;
        double remainder = last.Mass - fromLast;
        _buffer[lastIndex] = removeLast ? null : last with { Mass = remainder };
        _mass.Add(-last.Mass);
        _mass.Add(remainder);
        int removed = wholeBeforeLast + (removeLast ? 1 : 0);
        if (start)
            _head = Index(removed);
        _count -= removed;
        if (_count == 0)
            _mass = default;
    }

    private void Validate(WaveBatch batch)
    {
        Guard.IsNotNull(batch);
        Guard.IsNotNull(batch.Fluid);
        Guard.IsNotNull(batch.Fluid.Mixture);
        Guard.IsTrue(double.IsFinite(batch.Mass) && batch.Mass > 0, nameof(batch));
        Guard.IsTrue(double.IsFinite(batch.Fluid.Temperature) && batch.Fluid.Temperature > 0, nameof(batch));
        _model.Validate(batch.Fluid.Mixture);
    }

    private static double FractionDifference(IFluidMixture first, IFluidMixture second)
    {
        double difference = 0;
        foreach (var (id, fraction) in first.Fractions)
            difference = Math.Max(difference, Math.Abs(fraction - second.Fractions.GetValueOrDefault(id)));
        foreach (var (id, fraction) in second.Fractions)
            if (!first.Fractions.ContainsKey(id))
                difference = Math.Max(difference, fraction);
        return difference;
    }
}
