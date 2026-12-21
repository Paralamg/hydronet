using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

internal sealed partial class WavePipe
{
    private BatchQueue? _queue;
    private BatchProjection? _projection;
    private WaveFluid[]? _frozenFluids;
    private BatchTolerance _tolerance = new();
    private WaveBatch[]? _initial;
    private double[]? _boundaries;
    private double[] _densities = [];
    private IFluidPropertiesModel? _batchModel;
    private IFluidPropertiesModel BatchModel => _batchModel ??= _pipe.InletFlow.PropertiesModel
        ?? throw new InvalidOperationException($"Нет модели свойств у трубы {_pipe.Id}.");

    public bool RequiresSteadyRefresh { get; private set; }

    public WaveBatchProfile GetBatchProfile()
    {
        RequireBuilt();
        return _projection!.Snapshot(_queue!);
    }

    public void ConfigureBatches(WaveFill? fill, WaveFluid? fallback, BatchTolerance tolerance)
    {
        Guard.IsNotNull(tolerance);
        _tolerance = tolerance;
        _boundaries = null;
        _initial = null;
        if (_pipe.WaveSource is { _queue: { } source } previous)
        {
            _queue = previous._tolerance == tolerance && ReferenceEquals(previous._batchModel, BatchModel)
                ? source.Copy()
                : new BatchQueue(BatchModel, tolerance, source.Items);
            return;
        }

        if (fill is null)
        {
            if (fallback is null)
                throw new InvalidOperationException($"Не задан состав нефти в трубе {_pipe.Id}.");
            fill = new WaveFill(WaveFillUnit.Mass, [new(fallback, 1)]);
        }
        Guard.IsTrue(Enum.IsDefined(fill.Unit), nameof(fill));
        Guard.IsNotNull(fill.Parts);
        Guard.IsGreaterThan(fill.Parts.Count, 0);
        _initial = fill.Parts.Select(part =>
        {
            Guard.IsNotNull(part);
            return new WaveBatch(part.Fluid, part.Amount);
        }).ToArray();
        _queue = new BatchQueue(BatchModel, tolerance, _initial);
        if (fill.Unit == WaveFillUnit.LengthFraction)
        {
            Guard.IsTrue(Math.Abs(_queue.Mass - 1) <= 1e-12, nameof(fill));
            _boundaries = new double[_initial.Length];
            double fraction = 0;
            for (var i = 0; i < _initial.Length; i++)
                _boundaries[i] = (fraction += _initial[i].Mass) * _pipe.Length;
            _boundaries[^1] = _pipe.Length;
            IntegrateLengths(_pipe.ProfileCoordinateArray, _pipe.ProfilePressures);
        }
    }

    // Split each cell at the specified fronts. The volume-weighted density gives its total mass,
    // while the projection uses the actual masses on either side of every front.
    private void IntegrateLengths(double[] x, double[] pressures)
    {
        var masses = new double[_initial!.Length];
        _densities = new double[x.Length - 1];
        var part = 0;
        for (var i = 0; i < _densities.Length; i++)
        {
            var pressure = (pressures[i] + pressures[i + 1]) / 2;
            var left = x[i];
            double mass = 0;
            while (left < x[i + 1])
            {
                var right = Math.Min(x[i + 1], _boundaries![part]);
                var piece = (right - left) * _area * CreateState(pressure, _initial[part].Fluid).Density;
                mass += piece;
                masses[part] += piece;
                left = right;
                if (right == _boundaries[part])
                    part++;
            }
            _densities[i] = mass / (_area * (x[i + 1] - x[i]));
        }
        _queue = new BatchQueue(BatchModel, _tolerance,
            _initial.Select((batch, i) => batch with { Mass = masses[i] }).ToArray());
    }

    private void PrepareBatchCells(double[] coordinates, double[] pressures)
    {
        if (_queue is null)
            return;
        _projection = new BatchProjection(coordinates, _area);
        if (_boundaries is not null)
            IntegrateLengths(coordinates, pressures);
        else
        {
            _densities = new double[coordinates.Length - 1];
            var average = BatchMixing.Blend(BatchModel, _queue.Items, byEnthalpy: false);
            for (var i = 0; i < _densities.Length; i++)
                _densities[i] = CreateState((pressures[i] + pressures[i + 1]) / 2, average).Density;
        }
        _projection.Update(_densities, _queue, BatchModel);
        _frozenFluids = [.. _projection.Cells];
    }

    private void ProjectAcceptedLayer()
    {
        for (var i = 0; i < _densities.Length; i++)
            _densities[i] = CreateState((_pressures[i] + _pressures[i + 1]) / 2, _frozenFluids![i]).Density;
        _projection!.Update(_densities, _queue!, BatchModel);
    }

    public void FinishInitialization()
    {
        RequireBuilt();
        ProjectAcceptedLayer();
        if (_initial is not null)
        {
            var scale = _projection!.MassAt(_pipe.Length) / _initial.Sum(b => b.Mass);
            var batches = new WaveBatch[_initial.Length];
            for (var i = 0; i < batches.Length; i++)
            {
                var mass = _boundaries is null ? _initial[i].Mass * scale
                    : _projection.MassAt(_boundaries[i]) - _projection.MassAt(i == 0 ? 0 : _boundaries[i - 1]);
                batches[i] = new WaveBatch(_initial[i].Fluid, mass);
            }
            _queue = new BatchQueue(BatchModel, _tolerance, batches);
            _projection.Update(_densities, _queue, BatchModel);
        }
        RequiresSteadyRefresh = UpdateFrozenCells() && _initial is not null;
    }

    private bool UpdateFrozenCells()
    {
        var changed = false;
        for (var i = 0; i < _densities.Length; i++)
        {
            var fluid = _projection!.Cells[i];
            var old = _frozenFluids![i];
            if (Math.Abs(old.Temperature - fluid.Temperature) <= _tolerance.Temperature &&
                WithinTolerance(old.Mixture, fluid.Mixture) && WithinTolerance(fluid.Mixture, old.Mixture))
                continue;
            changed = true;
            _frozenFluids[i] = fluid;
            var state = CreateState((_pressures[i] + _pressures[i + 1]) / 2, fluid);
            var rise = _heights[i + 1] - _heights[i];
            if (i == _cells)
                _box = new BoxSegment(_coordinates[i + 1] - _coordinates[i], _area, _waveSpeed, state,
                    _diameter, _roughness, rise, _resistanceMultiplier);
            else
            {
                _cellStates[i] = state;
                _cellFriction[i] = new FrozenPipeFriction(state, _diameter, _cellLength, _roughness, rise, _resistanceMultiplier);
                _staticSources[i] = Source(i, 0).Value;
            }
        }
        return changed;
    }

    private bool WithinTolerance(IFluidMixture a, IFluidMixture b) =>
        ReferenceEquals(a, b) || a.Fractions.All(pair =>
            Math.Abs(pair.Value - b.Fractions.GetValueOrDefault(pair.Key)) <= _tolerance.Fraction);
}
