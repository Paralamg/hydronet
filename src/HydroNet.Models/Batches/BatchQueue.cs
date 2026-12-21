using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Waves;

namespace HydroNet.Models.Batches;

internal sealed class BatchQueue
{
    private readonly IFluidPropertiesModel _model;
    private readonly BatchTolerance _tolerance;
    private Entry[] _buffer;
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
        _buffer = new Entry[Math.Max(4, initial.Count)];
        foreach (var batch in initial)
        {
            Validate(batch);
            _buffer[_count++] = new Entry(batch);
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
        _buffer = source.CopyBuffer(Math.Max(4, _count));
    }

    internal double Mass => _mass.Value;
    internal int Count => _count;
    internal double MassAt(int offset) => _buffer[Index(offset)].Mass.Value;
    internal WaveFluid FluidAt(int offset) => _buffer[Index(offset)].Fluid;

    // Энтальпия при стандартном давлении не зависит от того, какая часть партии попала в ячейку.
    // Кэш живёт вместе с записью кольцевого буфера и копируется в снимок принятого слоя.
    internal double SpecificEnthalpy(int offset, IFluidPropertiesModel model)
    {
        ref var entry = ref _buffer[Index(offset)];
        bool cache = ReferenceEquals(model, _model) && model.CanCacheSpecificEnthalpy;
        if (cache && entry.Enthalpy is { } saved)
            return saved;
        var fluid = entry.Fluid;
        var value = model.CreateState(fluid.Mixture, StandardConditions.Pressure, fluid.Temperature).SpecificEnthalpy;
        if (cache)
            entry.Enthalpy = value;
        return value;
    }

    internal IReadOnlyList<WaveBatch> Items
    {
        get
        {
            var snapshot = new WaveBatch[_count];
            for (int offset = 0; offset < _count; offset++)
                snapshot[offset] = _buffer[Index(offset)].Batch;
            return Array.AsReadOnly(snapshot);
        }
    }

    internal bool CanWithdraw(double start, double end)
    {
        Guard.IsTrue(double.IsFinite(start) && start >= 0, nameof(start));
        Guard.IsTrue(double.IsFinite(end) && end >= 0, nameof(end));
        return HasMass(start, end);
    }

    private bool HasMass(double start, double end)
    {
        var surplus = _mass;
        surplus.Add(-start);
        surplus.Add(-end);
        return surplus.Value >= 0;
    }

    internal WaveFluid? Take(bool start, double mass)
    {
        Guard.IsTrue(double.IsFinite(mass) && mass >= 0, nameof(mass));
        if (!HasMass(mass, 0))
            throw new InvalidOperationException("Запрошенная масса превышает запас партий в трубе.");
        if (mass == 0)
            return null;

        // Сравниваем остаток после вычитания, пока малая поправка ещё различима.
        var remaining = new BatchMixing.Sum();
        remaining.Add(mass);
        var first = _buffer[EndIndex(start, 0)];
        var partial = first.Mass;
        partial.Subtract(remaining);
        if (partial.Value >= 0 || _count == 1)
        {
            Remove(start, 0, partial, remaining);
            return first.Fluid;
        }

        var parts = new List<WaveBatch> { first.Batch };
        remaining.Subtract(first.Mass);
        int lastOffset = 1;
        for (; ; lastOffset++)
        {
            var entry = _buffer[EndIndex(start, lastOffset)];
            partial = entry.Mass;
            partial.Subtract(remaining);
            if (partial.Value >= 0 || lastOffset == _count - 1)
            {
                parts.Add(partial.Value > 0 ? new WaveBatch(entry.Fluid, remaining.Value) : entry.Batch);
                break;
            }

            parts.Add(entry.Batch);
            remaining.Subtract(entry.Mass);
        }

        var fluid = BatchMixing.Blend(_model, parts);
        Remove(start, lastOffset, partial, remaining);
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
            var neighbor = _buffer[index];
            double fractionDifference = FractionDifference(neighbor.Fluid.Mixture, batch.Fluid.Mixture);
            double temperatureDifference = Math.Abs(neighbor.Fluid.Temperature - batch.Fluid.Temperature);
            if (fractionDifference <= _tolerance.Fraction && temperatureDifference <= _tolerance.Temperature)
            {
                var fluid = fractionDifference == 0 && temperatureDifference == 0
                    ? neighbor.Fluid
                    : BatchMixing.Blend(_model, [neighbor.Batch, batch]);
                neighbor.Mass.Add(batch.Mass);
                if (!ReferenceEquals(neighbor.Fluid, fluid))
                    neighbor.Enthalpy = null;
                neighbor.Fluid = fluid;
                _buffer[index] = neighbor;
                _mass = mass;
                return;
            }
        }

        if (_count == _buffer.Length)
        {
            _buffer = CopyBuffer(checked(2 * _buffer.Length));
            _head = 0;
        }
        if (start)
            _head = (_head + _buffer.Length - 1) % _buffer.Length;
        _buffer[start ? _head : Index(_count)] = new Entry(batch);
        _count++;
        _mass = mass;
    }

    internal WaveFluid? SingleFluid => _count == 1 ? _buffer[_head].Fluid : null;

    internal void AdvanceSingle(double start, double end)
    {
        var mass = _mass;
        mass.Add(start);
        mass.Add(-end);
        if (!double.IsFinite(mass.Value) || mass.Value <= 0)
            throw new InvalidOperationException("После переноса запас должен быть конечным и положительным.");
        _buffer[_head].Mass = _mass = mass;
    }

    internal BatchQueue Copy() => new(this);

    private int Index(int offset) => (_head + offset) % _buffer.Length;
    private int EndIndex(bool start, int offset) => Index(start ? offset : _count - 1 - offset);

    private Entry[] CopyBuffer(int capacity)
    {
        var copy = new Entry[capacity];
        for (int offset = 0; offset < _count; offset++)
            copy[offset] = _buffer[Index(offset)];
        return copy;
    }

    private void Remove(bool start, int wholeBeforeLast, BatchMixing.Sum remainder, BatchMixing.Sum fromLast)
    {
        for (int offset = 0; offset < wholeBeforeLast; offset++)
        {
            int index = EndIndex(start, offset);
            _mass.Subtract(_buffer[index].Mass);
            _buffer[index] = default;
        }

        int lastIndex = EndIndex(start, wholeBeforeLast);
        bool removeLast = remainder.Value <= 0;
        if (removeLast)
        {
            _mass.Subtract(_buffer[lastIndex].Mass);
            _buffer[lastIndex] = default;
        }
        else
        {
            _mass.Subtract(fromLast);
            _buffer[lastIndex].Mass = remainder;
        }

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

    private struct Entry
    {
        internal WaveFluid Fluid;
        internal BatchMixing.Sum Mass;
        internal double? Enthalpy;

        internal Entry(WaveBatch batch)
        {
            Fluid = batch.Fluid;
            Mass.Add(batch.Mass);
        }

        internal readonly WaveBatch Batch => new(Fluid, Mass.Value);
    }
}
