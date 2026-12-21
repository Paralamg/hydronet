using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;
using HydroNet.Models.Batches;

namespace HydroNet.Models.Pipes.Wave;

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
        if (_pendingProjection)
        {
            ProjectAcceptedLayer();
            _pendingProjection = false;
        }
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

    // У принятого слоя проекция и замороженные свойства могут отличаться из-за допуска
    // и запаздывания на шаг. Повторное вычисление изменило бы и фронты, и следующий шаг.
    private bool TryCopyBatchCells(double timeStep, double[] coordinates)
    {
        if (_queue is null || _initial is not null || _pipe.WaveSource is not { } source ||
            source._timeStep != timeStep || !ReferenceEquals(source._batchModel, BatchModel) ||
            !coordinates.AsSpan().SequenceEqual(source._coordinates))
            return false;

        _projection = source._projection!.Copy();
        _pendingProjection = source._pendingProjection;
        _uniform = source._uniform;
        _densities = [.. source._densities];
        _frozenFluids = [.. source._frozenFluids!];
        _cellStates = [.. source._cellStates];
        _cellFriction = [.. source._cellFriction];
        _staticSources = [.. source._staticSources];
        _cellLength = source._cellLength;
        _box = source._box;
        return true;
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
        if (_initial is null)
            RefineProjection(pressures);
        _frozenFluids = [.. _projection.Cells];
    }

    // На новой сетке массы партий и давления уже заданы. Согласуем плотности ячеек
    // с их составом независимо от допуска на слияние партий при последующем переносе.
    private void RefineProjection(double[] pressures)
    {
        const int maxPasses = 64;
        for (var pass = 0; pass < maxPasses; pass++)
        {
            double change = 0;
            for (var i = 0; i < _densities.Length; i++)
            {
                var pressure = (pressures[i] + pressures[i + 1]) / 2;
                var density = CreateState(pressure, _projection!.Cells[i]).Density;
                change = Math.Max(change, Math.Abs(density - _densities[i]) / _densities[i]);
                _densities[i] = density;
            }
            _projection!.Update(_densities, _queue!, BatchModel);
            if (change <= 1e-13)
                return;
        }
        throw new InvalidOperationException(
            $"Не согласованы плотности и состав ячеек трубы {_pipe.Id} за {maxPasses} проходов.");
    }

    private void ProjectAcceptedLayer()
    {
        if (_projection == _savedProjection)
            _projection = new BatchProjection(_coordinates, _area);
        for (var i = 0; i < _densities.Length; i++)
            _densities[i] = CreateState((_pressures[i] + _pressures[i + 1]) / 2, _frozenFluids![i]).Density;
        _projection!.Update(_densities, _queue!, BatchModel);
    }

    public void FinishInitialization()
    {
        RequireBuilt();
        if (_initial is null)
            return;
        ProjectAcceptedLayer();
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
        RequiresSteadyRefresh = UpdateFrozenCells();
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
            if (_frozenFluids == _savedFluids)
            {
                _frozenFluids = [.. _frozenFluids!];
                _cellStates = [.. _cellStates];
                _cellFriction = [.. _cellFriction];
                _staticSources = [.. _staticSources];
            }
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

    private BatchQueue? _savedQueue;
    private BatchProjection? _savedProjection;
    private WaveFluid[]? _savedFluids;
    private IFluidState[] _savedStates = [];
    private FrozenPipeFriction[] _savedFriction = [];
    private double[] _savedStaticSources = [];
    private BoxSegment? _savedBox;
    private bool _pendingProjection;
    private bool _savedPendingProjection;
    private WaveFluid? _uniform;
    private WaveFluid? _savedUniform;

    // Проекция и массивы свойств отделяются от снимка только при первой записи.
    private void SaveBatchLayer()
    {
        _savedQueue = _queue?.Copy();
        _savedProjection = _projection;
        _savedFluids = _frozenFluids;
        _savedStates = _cellStates;
        _savedFriction = _cellFriction;
        _savedStaticSources = _staticSources;
        _savedBox = _box;
        _savedPendingProjection = _pendingProjection;
        _savedUniform = _uniform;
    }

    private void RestoreBatchLayer()
    {
        _queue = _savedQueue?.Copy();
        _projection = _savedProjection;
        _frozenFluids = _savedFluids;
        _cellStates = _savedStates;
        _cellFriction = _savedFriction;
        _staticSources = _savedStaticSources;
        _box = _savedBox;
        _pendingProjection = _savedPendingProjection;
        _uniform = _savedUniform;
    }

    public (WaveFluid? Start, WaveFluid? End) Withdraw(double startMass, double endMass)
    {
        RequireBuilt();
        CheckStock(startMass, endMass);
        return (_queue!.Take(true, Math.Max(-startMass, 0)), _queue.Take(false, Math.Max(endMass, 0)));
    }

    private void CheckStock(double startMass, double endMass)
    {
        var left = Math.Max(-startMass, 0);
        var right = Math.Max(endMass, 0);
        if (!_queue!.CanWithdraw(left, right))
            throw new InvalidOperationException($"Труба {_pipe.Id}: перенос {startMass:G17} и {endMass:G17} кг превышает запас {_queue.Mass:G17} кг.");
    }

    public void Inject(double startMass, double endMass, WaveFluid? start, WaveFluid? end)
    {
        RequireBuilt();
        if (startMass > 0)
        {
            Guard.IsNotNull(start);
            _queue!.Add(true, new(start, startMass));
        }
        if (endMass < 0)
        {
            Guard.IsNotNull(end);
            _queue!.Add(false, new(end, -endMass));
        }
        if (!(_queue!.Mass > 0))
            throw new InvalidOperationException($"Труба {_pipe.Id}: после переноса запас должен быть положительным.");
    }

    public WaveFluid? UniformFluid
    {
        get
        {
            if (_queue?.SingleFluid is not { } fluid)
                return null;
            if (!ReferenceEquals(_uniform, fluid))
                foreach (var cell in _frozenFluids!)
                    if (!ReferenceEquals(cell, fluid))
                        return null;
            return _uniform = fluid;
        }
    }

    public void AdvanceUniform(double startMass, double endMass)
    {
        if (UniformFluid is null)
            throw new InvalidOperationException($"Труба {_pipe.Id} заполнена неоднородно.");
        CheckStock(startMass, endMass);
        _queue!.AdvanceSingle(startMass, endMass);
        _pendingProjection = true;
    }

    public void RefreshBatchCells()
    {
        RequireBuilt();
        // При неизменной однородной нефти давление влияет только на диагностику запаса.
        if (UniformFluid is not null)
        {
            _pendingProjection = true;
            return;
        }
        _uniform = null;
        _pendingProjection = false;
        ProjectAcceptedLayer();
        UpdateFrozenCells();
    }
}
