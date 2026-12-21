using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Batches;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Pipes.Wave;

/// <summary>
/// Волновая расчётная труба описания <see cref="PipeModel"/> на собственной сетке под внутренний шаг Δt: N ячеек
/// метода характеристик длиной cΔt (Cr = 1, трение по трапеции) и, если длина не кратна ячейке, сегмент Прейсмана
/// у выхода; у трубы короче ячейки — один сегмент Прейсмана на всю длину.
/// </summary>
/// <remarks>
/// Скорость волны одна на трубу и заморожена при среднем давлении профиля описания; плотность и вязкость
/// заморожены по сегментам. Стык ячеек МХ2 и остатка исключается внутри трубы, поэтому при N ≥ 1 концы развязаны.
/// Трение в новой точке: во внутренних точках трапеция решается точно (λ при прогнозном расходе, один квадратный
/// корень); на концах, в стыке и в сегменте Прейсмана оно линеаризовано около расхода принятого слоя, чтобы закон
/// концов для сети оставался линейным (приёмка этапа 4.1, results/09-fixed-step.md).
/// После <see cref="Activate"/> труба — источник профиля описания: его давления и расходы — принятый слой этой
/// трубы в точках <see cref="Coordinates"/>.
/// </remarks>
internal sealed class WavePipe : IRangedWaveArc, IWaveBatchArc
{
    private readonly PipeModel _pipe;
    private readonly double _diameter;
    private readonly double _area;
    private readonly double _roughness;
    private readonly double _resistanceMultiplier;

    private double _timeStep;
    private double _waveSpeed;
    private int _cells;
    private double _cellLength;
    private BoxSegment? _box;
    private double[] _coordinates = [];
    private double[] _heights = [];
    private IFluidState[] _cellStates = [];
    private double[] _staticSources = [];
    private FrozenPipeFriction[] _cellFriction = [];
    // Sources of the MOC cells and their flow slopes at the accepted flows of the cell's start and end points,
    // computed once per step: each is used by two points (or a point and an end characteristic).
    private double[] _startSources = [];
    private double[] _startSlopes = [];
    private double[] _endSources = [];
    private double[] _endSlopes = [];
    private double[] _pressures = [];
    private double[] _massFlowRates = [];
    private double[] _workPressures = [];
    private double[] _workFlows = [];
    private JunctionLaw _junction;
    private bool _isBuilt;
    private bool _isPrepared;

    /// <summary>Создаёт волновую расчётную трубу описания.</summary>
    /// <param name="pipe">Описание трубы.</param>
    public WavePipe(PipeModel pipe)
    {
        _pipe = pipe;
        _diameter = pipe.Diameter;
        _area = pipe.Area;
        _roughness = pipe.Roughness;
        _resistanceMultiplier = pipe.ResistanceMultiplier;
    }

    /// <summary>Координаты точек сетки от начала трубы, м; массив не копируется.</summary>
    internal double[] Coordinates => _coordinates;
    internal int SteadySegmentCount => _cells + (HasBox ? 1 : 0);

    private double[]? _savedPressures;
    private double[]? _savedFlows;

    public void SaveLayer()
    {
        RequireBuilt();
        if (_savedPressures?.Length != _pressures.Length || _savedFlows?.Length != _massFlowRates.Length)
            (_savedPressures, _savedFlows) = (new double[_pressures.Length], new double[_massFlowRates.Length]);
        if (_queue is not null)
            SaveBatchLayer();
        Array.Copy(_pressures, _savedPressures, _pressures.Length);
        Array.Copy(_massFlowRates, _savedFlows, _massFlowRates.Length);
    }

    public void RestoreLayer()
    {
        if (_savedPressures is null || _savedFlows is null)
            throw new InvalidOperationException("Слой волновой трубы не сохранён.");
        if (_queue is not null)
            RestoreBatchLayer();
        Array.Copy(_savedPressures, _pressures, _pressures.Length);
        Array.Copy(_savedFlows, _massFlowRates, _massFlowRates.Length);
        _isPrepared = false;
    }

    public double CurrentWaveSpeed()
    {
        RequireBuilt();
        return WaveSpeed.Compute(CreateState(_pressures.Average()), _diameter, _pipe.Wall);
    }

    private void RequireBuilt()
    {
        if (!_isBuilt)
            throw new InvalidOperationException("Волновая труба не построена.");
    }
    internal bool IsBuilt => _isBuilt;

    public ISegmentedArc SteadyView
    {
        get
        {
            RequireBuilt();
            return new WaveSteadyView(this);
        }
    }

    /// <summary>Стационарный закон сегмента сетки с замороженными свойствами: ячейка МХ или сегмент Прейсмана.</summary>
    internal ArcParameters SteadySegmentLaw(int segment, double dp, double flow) =>
        segment < _cells
            ? MassFlowLaws.FrozenPipe(dp, flow, _cellStates[segment], _diameter, _cellLength, _roughness,
                _heights[segment + 1] - _heights[segment], _resistanceMultiplier)
            : _box!.SteadyLaw(dp, flow);

    internal double SteadyZeroFlowSlope(int segment, double pressureScale) =>
        segment < _cells
            ? PipeModel.ZeroFlowSlope(_cellStates[segment], pressureScale, _diameter, _area, _cellLength,
                _resistanceMultiplier)
            : _box!.ZeroFlowSlope(pressureScale);

    /// <summary>Записывает стационарный профиль сетки как принятый слой; расходы точек — как у описания трубы.</summary>
    internal void SetSteadyLayer(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates)
    {
        var count = SteadySegmentCount;
        Guard.IsTrue(pointPressures.Count == count + 1, nameof(pointPressures));
        Guard.IsTrue(segmentMassFlowRates.Count == count, nameof(segmentMassFlowRates));
        Guard.IsTrue(pointPressures.All(p => double.IsFinite(p) && p > 0), nameof(pointPressures));
        Guard.IsTrue(segmentMassFlowRates.All(double.IsFinite), nameof(segmentMassFlowRates));
        for (var i = 0; i <= count; i++)
            _pressures[i] = pointPressures[i];
        _massFlowRates[0] = segmentMassFlowRates[0];
        _massFlowRates[count] = segmentMassFlowRates[count - 1];
        for (var i = 1; i < count; i++)
            _massFlowRates[i] = (segmentMassFlowRates[i - 1] + segmentMassFlowRates[i]) / 2;
        _isPrepared = false;
    }

    /// <summary>Давления принятого слоя в точках сетки, Па; массив не копируется.</summary>
    internal double[] AcceptedPressures => _pressures;

    /// <summary>Расходы принятого слоя в точках сетки, кг/с; массив не копируется.</summary>
    internal double[] AcceptedFlows => _massFlowRates;

    /// <inheritdoc/>
    public bool IsWave => true;

    /// <inheritdoc/>
    public bool IsFrozen => _isBuilt && _pipe.WaveSource == this;

    /// <inheritdoc/>
    public bool HasDecoupledEnds => _cells >= 1;

    private bool HasBox => _box is not null;

    private int LastPoint => _coordinates.Length - 1;

    internal double PressureAt(double x) => Interpolate(_pressures, x);

    internal double FlowAt(double x) => Interpolate(_massFlowRates, x);

    // Все ячейки, кроме возможного остатка на выходе, имеют длину cΔt.
    // В узле сетки используем левую ячейку, как при переносе всего профиля.
    private double Interpolate(double[] values, double x)
    {
        var cell = Math.Min((int)(x / _cellLength), LastPoint - 1);
        if (cell > 0 && x <= _coordinates[cell])
            cell--;
        return ProfileTransfer.InSegment(_coordinates, values, cell, x);
    }

    public (double TimeStep, double WaveSpeed)? PreviousGrid =>
        _pipe.WaveSource is { } source && source != this ? (source._timeStep, source._waveSpeed) : null;

    /// <inheritdoc/>
    /// <remarks>Температура и состав усредняются по массам партий. Затраты O(n) по точкам профиля.</remarks>
    public double EstimateWaveSpeed()
    {
        _pipe.RequireProfile();
        // Direct clients without batch configuration use the active grid to recover its step.
        if (_queue is null && PreviousGrid is { } previous)
            return previous.WaveSpeed;
        var pressures = _pipe.ProfilePressures;
        return WaveSpeed.Compute(CreateState(pressures.Average()), _diameter, _pipe.Wall);
    }

    /// <inheritdoc/>
    /// <remarks>Затраты O(n) вычислений свойств среды для n сегментов новой сетки и O(n + m) на перенос профиля.</remarks>
    public WaveGrid Build(double timeStep)
    {
        if (!double.IsFinite(timeStep) || timeStep <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep, "Шаг по времени должен быть положительным и конечным.");
        var waveSpeed = PreviousGrid is { } previous && previous.TimeStep == timeStep
            ? previous.WaveSpeed : EstimateWaveSpeed();
        var layout = WaveGridLayout.Create(_pipe.Length, waveSpeed, timeStep);
        var cells = layout.CharacteristicSegments;
        var boxLength = cells == 0 ? _pipe.Length : layout.RemainderLength;
        var hasBox = boxLength > 0;
        var points = cells + 1 + (hasBox && cells > 0 ? 1 : 0);
        if (cells == 0)
            points = 2;

        var coordinates = new double[points];
        for (var i = 0; i <= cells; i++)
            coordinates[i] = i * layout.CellLength;
        coordinates[^1] = _pipe.Length;

        var pressures = ProfileTransfer.Linear(_pipe.ProfileCoordinateArray, _pipe.ProfilePressures, coordinates);
        var flows = ProfileTransfer.Linear(_pipe.ProfileCoordinateArray, _pipe.ProfilePointFlows, coordinates);
        var heights = ProfileTransfer.Linear(_pipe.Coordinates, _pipe.Heights, coordinates);

        if (!TryCopyBatchCells(timeStep, coordinates))
        {
            PrepareBatchCells(coordinates, pressures);
            var states = new IFluidState[cells];
            for (var k = 0; k < cells; k++)
                states[k] = CreateState(0.5 * (pressures[k] + pressures[k + 1]), _frozenFluids?[k]);
            BoxSegment? box = null;
            if (hasBox)
            {
                var first = points - 2;
                box = new BoxSegment(boxLength, _area, waveSpeed, CreateState(0.5 * (pressures[first] + pressures[first + 1]), _frozenFluids?[first]),
                    _diameter, _roughness, heights[first + 1] - heights[first], _resistanceMultiplier);
            }
            _box = box;
            _cellLength = layout.CellLength;
            _cellStates = states;
            _cellFriction = new FrozenPipeFriction[cells];
            for (var k = 0; k < cells; k++)
                _cellFriction[k] = new FrozenPipeFriction(states[k], _diameter, _cellLength, _roughness,
                    heights[k + 1] - heights[k], _resistanceMultiplier);
            _staticSources = new double[cells];
            for (var k = 0; k < cells; k++)
                _staticSources[k] = Source(k, 0).Value;
        }

        _timeStep = timeStep;
        _waveSpeed = waveSpeed;
        _cells = cells;
        _coordinates = coordinates;
        _heights = heights;
        (_startSources, _startSlopes) = (new double[cells], new double[cells]);
        (_endSources, _endSlopes) = (new double[cells], new double[cells]);
        _pressures = pressures;
        _massFlowRates = flows;
        _workPressures = new double[points];
        _workFlows = new double[points];
        _isBuilt = true;
        _isPrepared = false;
        return new WaveGrid(_pipe.Id, waveSpeed, layout.CellLength, cells, hasBox ? boxLength : 0);
    }

    /// <inheritdoc/>
    public void Activate()
    {
        if (!_isBuilt)
            throw new InvalidOperationException("Волновая труба не построена.");
        _isPrepared = false;
        if (_queue is not null && (_pipe.InletFlow.Mixture is null || _pipe.OutletFlow.Mixture is null))
        {
            var items = _queue.Items;
            if (_pipe.InletFlow.Mixture is null)
                _pipe.InletFlow = _pipe.InletFlow with { Mixture = items[0].Fluid.Mixture, Temperature = items[0].Fluid.Temperature };
            if (_pipe.OutletFlow.Mixture is null)
                _pipe.OutletFlow = _pipe.OutletFlow with { Mixture = items[^1].Fluid.Mixture, Temperature = items[^1].Fluid.Temperature };
        }
        _pipe.WaveSource = this;
    }

    private IFluidState CreateState(double pressure, WaveFluid? fluid = null)
    {
        if (fluid is null && _queue is not null)
            fluid = _queue.SingleFluid ?? BatchMixing.Blend(BatchModel, _queue.Items);
        var model = _pipe.InletFlow.PropertiesModel;
        var mixture = fluid?.Mixture ?? _pipe.InletFlow.Mixture;
        if (model is null || mixture is null)
            throw new InvalidOperationException("Для заморозки свойств требуются состав и привязка к модели среды на входе трубы.");
        var state = model.CreateState(mixture, pressure, fluid?.Temperature ?? _pipe.InletFlow.Temperature);
        // Force evaluation before parallel hydraulic preparation.
        _ = state.KinematicViscosity;
        _ = state.Density;
        return state;
    }

    private void RequireFrozen()
    {
        if (!IsFrozen)
            throw new InvalidOperationException("Волновая труба не активна.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Затраты O(N) по ячейкам: закон трения ячейки — дважды при расходах принятого слоя на её концах и дважды на
    /// внутреннюю точку при прогнозном расходе; O(1) на сегмент Прейсмана.
    /// </remarks>
    public WaveEnds PrepareStep()
    {
        BeginPreparation();
        if (_cells > 0)
            PrepareRange(0, _cells, out _);
        return FinishPreparation();
    }

    /// <inheritdoc/>
    public void BeginPreparation()
    {
        RequireFrozen();
        _isPrepared = false;
    }

    /// <inheritdoc/>
    public void PrepareRange(int start, int end, out bool sourcesReady)
    {
        sourcesReady = false;
        Guard.IsInRange(start, 0, _cells);
        Guard.IsInRange(end, start + 1, _cells + 1);
        for (var k = start; k < end; k++)
        {
            (_startSources[k], _startSlopes[k]) = Source(k, _massFlowRates[k]);
            (_endSources[k], _endSlopes[k]) = Source(k, _massFlowRates[k + 1]);
        }

        sourcesReady = true;
        for (var i = start + 1; i < end; i++)
            WriteInterior(i);
    }

    /// <inheritdoc/>
    public void PrepareBoundary(int point)
    {
        Guard.IsInRange(point, 1, _cells);
        WriteInterior(point);
    }

    private void WriteInterior(int i)
    {
        var (pressure, flow) = Interior(i);
        if (!double.IsFinite(pressure) || pressure <= 0 || !double.IsFinite(flow))
            throw new InvalidOperationException(
                $"В точке {i} волновой трубы {_pipe.Id} получено недопустимое давление {pressure} Па или расход {flow} кг/с.");
        _workPressures[i] = pressure;
        _workFlows[i] = flow;
    }

    /// <inheritdoc/>
    public WaveEnds FinishPreparation()
    {
        WaveEnds ends;
        if (_cells == 0)
            ends = ShortPipeEnds();
        else
        {
            var (inletInvariant, inletResistance) = Backward(0);
            var inletFlow = -inletInvariant / inletResistance;
            var inletSlope = 1 / inletResistance;
            var (outletInvariant, outletResistance) = Forward(_cells);
            double outletFlow, outletSlope;
            if (HasBox)
            {
                _junction = JunctionLaw.Create(_box!.Equations(_timeStep, _pressures[_cells], _massFlowRates[_cells],
                    _pressures[^1], _massFlowRates[^1]), outletInvariant, outletResistance);
                (outletFlow, outletSlope) = (_junction.OutletFlow, _junction.OutletSlope);
            }
            else
                (outletFlow, outletSlope) = (outletInvariant / outletResistance, -1 / outletResistance);
            ends = new WaveEnds(inletFlow, inletSlope, 0, outletFlow, 0, outletSlope);
        }

        if (!double.IsFinite(ends.InletFlow) || !double.IsFinite(ends.InletByInlet) ||
            !double.IsFinite(ends.InletByOutlet) || !double.IsFinite(ends.OutletFlow) ||
            !double.IsFinite(ends.OutletByInlet) || !double.IsFinite(ends.OutletByOutlet))
            throw new InvalidOperationException($"Закон концов волновой трубы {_pipe.Id} неконечен.");
        _isPrepared = true;
        return ends;
    }

    private WaveEnds ShortPipeEnds()
    {
        var (c, m) = _box!.Equations(_timeStep, _pressures[0], _massFlowRates[0], _pressures[1], _massFlowRates[1]);
        var det = c.InletFlow * m.OutletFlow - c.OutletFlow * m.InletFlow;
        return new WaveEnds(
            (m.OutletFlow * c.Rhs - c.OutletFlow * m.Rhs) / det,
            (-m.OutletFlow * c.InletPressure + c.OutletFlow * m.InletPressure) / det,
            (-m.OutletFlow * c.OutletPressure + c.OutletFlow * m.OutletPressure) / det,
            (c.InletFlow * m.Rhs - m.InletFlow * c.Rhs) / det,
            (-c.InletFlow * m.InletPressure + m.InletFlow * c.InletPressure) / det,
            (-c.InletFlow * m.OutletPressure + m.InletFlow * c.OutletPressure) / det);
    }

    // Interior point: predictor with the new-point friction linearized about the accepted flow, then the
    // trapezoid solved exactly for m with λ frozen at the predicted flow (m + K m|m| = q).
    private (double Pressure, double Flow) Interior(int i)
    {
        var wave = _waveSpeed / _area;
        var half = 0.5 * _timeStep;
        var footForward = _massFlowRates[i - 1];
        var footBackward = _massFlowRates[i + 1];
        var accepted = _massFlowRates[i];
        var plus = _pressures[i - 1] + wave * (footForward + half * _startSources[i - 1]);
        var minus = _pressures[i + 1] - wave * (footBackward + half * _endSources[i]);
        var (source1, slope1) = (_endSources[i - 1], _endSlopes[i - 1]);
        var (source2, slope2) = (_startSources[i], _startSlopes[i]);
        var forward = plus + wave * half * (source1 - slope1 * accepted);
        var backward = minus - wave * half * (source2 - slope2 * accepted);
        var left = wave * (1 - half * slope1);
        var right = wave * (1 - half * slope2);
        if (!double.IsFinite(left) || left <= 0 || !double.IsFinite(right) || right <= 0)
            throw new InvalidOperationException(
                $"Сопротивление характеристики в точке {i} волновой трубы {_pipe.Id} недопустимо.");
        var predicted = (forward - backward) / (left + right);
        var square = predicted * Math.Abs(predicted);
        if (square == 0)
            return ((right * forward + left * backward) / (left + right), predicted);

        var static1 = _staticSources[i - 1];
        var static2 = _staticSources[i];
        var k1 = (Source(i - 1, predicted).Value - static1) / square;
        var k2 = (Source(i, predicted).Value - static2) / square;
        var friction = -half * (k1 + k2) / 2;
        var q = ((plus - minus) / wave + half * (static1 + static2)) / 2;
        var flow = friction > 0 ? 2 * q / (1 + Math.Sqrt(1 + 4 * friction * Math.Abs(q))) : q;
        var pressure = plus - wave * (flow - half * (static1 + k1 * flow * Math.Abs(flow)));
        return (pressure, flow);
    }

    // C+ characteristic into point `point` from point - 1 over cell point - 1 (Cr = 1: the foot is the neighbour).
    private (double Invariant, double Resistance) Forward(int point)
    {
        var cell = point - 1;
        var (impulse, resistance) = Characteristic(point, _massFlowRates[point - 1], _startSources[cell],
            _endSources[cell], _endSlopes[cell]);
        return (_pressures[point - 1] + impulse, resistance);
    }

    // C- characteristic into point `point` from point + 1 over cell point.
    private (double Invariant, double Resistance) Backward(int point)
    {
        var cell = point;
        var (impulse, resistance) = Characteristic(point, _massFlowRates[point + 1], _endSources[cell],
            _startSources[cell], _startSlopes[cell]);
        return (_pressures[point + 1] - impulse, resistance);
    }

    // footSource is the cell source at the foot's accepted flow; source and slope are at the point's accepted flow.
    private (double Impulse, double Resistance) Characteristic(int point, double footFlow, double footSource,
        double source, double slope)
    {
        var wave = _waveSpeed / _area;
        var half = 0.5 * _timeStep;
        var accepted = _massFlowRates[point];
        var resistance = wave * (1 - half * slope);
        if (!double.IsFinite(resistance) || resistance <= 0)
            throw new InvalidOperationException(
                $"Сопротивление характеристики в точке {point} волновой трубы {_pipe.Id} недопустимо: {resistance} Па·с/кг.");
        return (wave * (footFlow + half * footSource + half * (source - slope * accepted)), resistance);
    }

    private (double Value, double Slope) Source(int cell, double flow)
    {
        var (residual, flowDerivative) = _cellFriction[cell].At(flow);
        var scale = _area / _cellLength;
        return (scale * residual, scale * flowDerivative);
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">Неконечное значение или неположительное давление.</exception>
    public void CompleteStep(double inletPressure, double inletMassFlowRate, double outletPressure, double outletMassFlowRate)
    {
        if (!_isPrepared || !IsFrozen)
            throw new InvalidOperationException("Шаг волновой трубы не подготовлен.");
        Guard.IsTrue(double.IsFinite(inletPressure) && inletPressure > 0, nameof(inletPressure));
        Guard.IsTrue(double.IsFinite(outletPressure) && outletPressure > 0, nameof(outletPressure));
        Guard.IsTrue(double.IsFinite(inletMassFlowRate), nameof(inletMassFlowRate));
        Guard.IsTrue(double.IsFinite(outletMassFlowRate), nameof(outletMassFlowRate));
        if (HasBox && _cells > 0)
        {
            var (pressure, flow) = _junction.Junction(outletPressure);
            if (!double.IsFinite(pressure) || pressure <= 0 || !double.IsFinite(flow))
                throw new InvalidOperationException(
                    $"В стыке волновой трубы {_pipe.Id} получено недопустимое давление {pressure} Па или расход {flow} кг/с.");
            _workPressures[_cells] = pressure;
            _workFlows[_cells] = flow;
        }
        _workPressures[0] = inletPressure;
        _workFlows[0] = inletMassFlowRate;
        _workPressures[LastPoint] = outletPressure;
        _workFlows[LastPoint] = outletMassFlowRate;
        (_pressures, _workPressures) = (_workPressures, _pressures);
        (_massFlowRates, _workFlows) = (_workFlows, _massFlowRates);
        _pipe.InletFlow = _pipe.InletFlow with { Pressure = inletPressure, MassFlowRate = inletMassFlowRate };
        _pipe.OutletFlow = _pipe.OutletFlow with { Pressure = outletPressure, MassFlowRate = outletMassFlowRate };
        _isPrepared = false;
    }

    /// <summary>
    /// Стык J ячеек МХ2 и остатка: характеристика C⁺ в J (p_J + R·m_J = I) и два уравнения сегмента Прейсмана J–B
    /// дают расходы m_J и m_B как линейные функции p_B (дополнение Шура 1×1).
    /// </summary>
    private readonly record struct JunctionLaw(double Invariant, double Resistance, double E1, double E2,
        double S1, double S2, double A2, double B2, double C2, double D2, double Det)
    {
        public static JunctionLaw Create((BoxRow Continuity, BoxRow Momentum) rows, double invariant, double resistance)
        {
            var (c, m) = rows;
            var e1 = c.InletFlow - c.InletPressure * resistance;
            var e2 = m.InletFlow - m.InletPressure * resistance;
            var s1 = c.Rhs - c.InletPressure * invariant;
            var s2 = m.Rhs - m.InletPressure * invariant;
            return new JunctionLaw(invariant, resistance, e1, e2, s1, s2, c.OutletPressure, c.OutletFlow,
                m.OutletPressure, m.OutletFlow, e1 * m.OutletFlow - c.OutletFlow * e2);
        }

        public double OutletFlow => (E1 * S2 - E2 * S1) / Det;

        public double OutletSlope => (E2 * A2 - E1 * C2) / Det;

        public (double Pressure, double Flow) Junction(double outletPressure)
        {
            var flow = (D2 * (S1 - A2 * outletPressure) - B2 * (S2 - C2 * outletPressure)) / Det;
            return (Invariant - Resistance * flow, flow);
        }
    }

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
            var average = BatchMixing.Blend(BatchModel, _queue.Items);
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

    public bool SupportsParallelRefresh => BatchModel.SupportsConcurrentEvaluation &&
        ReferenceEquals(BatchModel, _pipe.InletFlow.PropertiesModel);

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
