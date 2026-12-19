using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>
/// Волновая расчётная труба описания <see cref="PipeModel"/>: метод характеристик с трением по трапеции на сетке
/// геометрии описания, два слоя профиля и замороженные свойства среды.
/// </summary>
/// <remarks>
/// После <see cref="FreezeProperties"/> труба становится источником профиля описания: его давления и расходы —
/// принятый слой этой трубы. Замороженные состояния среды принадлежат только этой трубе.
/// </remarks>
internal sealed class WavePipe : IWaveArc
{
    private readonly PipeModel _pipe;
    private readonly double _diameter;
    private readonly double _area;
    private readonly double _roughness;
    private readonly double _segmentLength;
    private readonly double _resistanceMultiplier;
    private readonly double[] _heights;
    private double[] _pressures = [];
    private double[] _massFlowRates = [];
    private IFluidState[] _frozenStates = [];
    private double[] _waveSpeeds = [];
    private double[] _workPressures = [];
    private double[] _workFlows = [];
    private bool _isFrozen;
    private bool _isPrepared;

    /// <summary>Шаг Куранта принятого слоя, с; NaN — ещё не вычислен для текущего слоя.</summary>
    private double _maxTimeStep = double.NaN;

    /// <summary>Создаёт незамороженную волновую трубу описания.</summary>
    /// <param name="pipe">Описание волновой трубы.</param>
    public WavePipe(PipeModel pipe)
    {
        _pipe = pipe;
        _diameter = pipe.Diameter;
        _area = pipe.Area;
        _roughness = pipe.Roughness;
        _segmentLength = pipe.SegmentLength;
        _resistanceMultiplier = pipe.ResistanceMultiplier;
        _heights = pipe.HeightArray;
        SegmentCount = pipe.SegmentCount;
    }

    /// <summary>Число сегментов сетки.</summary>
    public int SegmentCount { get; }

    /// <summary>Давления принятого слоя, Па; массив принадлежит трубе.</summary>
    internal double[] AcceptedPressures => _pressures;

    /// <summary>Расходы в точках принятого слоя, кг/с; массив принадлежит трубе.</summary>
    internal double[] AcceptedFlows => _massFlowRates;

    /// <inheritdoc/>
    public bool IsWave => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Заморозка действует, пока эта труба — источник профиля описания: новый стационарный профиль описания, его
    /// очистка или заморозка другой волновой трубы того же описания её снимают. Пока труба заморожена, снимки
    /// графа не сохраняют и не восстанавливают профиль описания: откат шага выполняют два слоя.
    /// </remarks>
    public bool IsFrozen => _isFrozen && _pipe.WaveSource == this;

    /// <inheritdoc/>
    /// <remarks>
    /// На каждом сегменте создаётся собственное состояние среды при среднем давлении его концов (состав
    /// и температура — из <see cref="InletFlow"/>) и скорость волны по <see cref="Wall"/>. Затраты O(N)
    /// вычислений свойств. При ошибке прежняя заморозка не меняется.
    /// </remarks>
    public void FreezeProperties()
    {
        _pipe.RequireProfile();

        var model = _pipe.InletFlow.PropertiesModel;
        var mixture = _pipe.InletFlow.Mixture;
        if (model is null || mixture is null)
            throw new InvalidOperationException("Для заморозки свойств требуются состав и привязка к модели среды на входе трубы.");

        var pressures = _pipe.ProfilePressures;
        var states = new IFluidState[SegmentCount];
        var speeds = new double[SegmentCount];
        for (var k = 0; k < SegmentCount; k++)
        {
            var state = model.CreateState(mixture, pressures[k] * 0.5 + pressures[k + 1] * 0.5, _pipe.InletFlow.Temperature);
            speeds[k] = WaveSpeed.Compute(state, _diameter, _pipe.Wall);
            // Properties are evaluated now: the steps never call the properties model.
            _ = state.KinematicViscosity;
            states[k] = state;
        }

        _frozenStates = states;
        _waveSpeeds = speeds;
        _pressures = pressures.ToArray();
        _massFlowRates = _pipe.ProfilePointFlows.ToArray();
        _workPressures = new double[SegmentCount + 1];
        _workFlows = new double[SegmentCount + 1];
        _isFrozen = true;
        _isPrepared = false;
        _maxTimeStep = double.NaN;
        _pipe.WaveSource = this;
    }

    private void RequireFrozen()
    {
        if (!IsFrozen)
            throw new InvalidOperationException("Свойства волновой трубы не заморожены.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// min_k Δx/(c_k + max|u|) по концам сегмента k, u = G/(ρ_k·S) по принятому слою. Затраты O(N) при первом
    /// вызове для слоя, затем O(1): значение хранится до смены слоя (<see cref="CompleteStep"/>,
    /// <see cref="FreezeProperties"/>).
    /// </remarks>
    public double GetMaxTimeStep()
    {
        RequireFrozen();
        if (double.IsNaN(_maxTimeStep))
            _maxTimeStep = ComputeMaxTimeStep();
        return _maxTimeStep;
    }

    private double ComputeMaxTimeStep()
    {
        var limit = double.PositiveInfinity;
        for (var k = 0; k < SegmentCount; k++)
        {
            var flow = Math.Max(Math.Abs(_massFlowRates[k]), Math.Abs(_massFlowRates[k + 1]));
            var velocity = flow / (_frozenStates[k].Density * _area);
            limit = Math.Min(limit, _segmentLength / (_waveSpeeds[k] + velocity));
        }

        return limit;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// Основание характеристики C⁺ точки i лежит в сегменте слева на x_i − c·Δt, C⁻ — в сегменте справа
    /// на x_i + c·Δt; p и G в основании линейно интерполируются по принятому слою, c и источник берутся по
    /// сегменту основания. Источник сегмента s_k(G) = (S/Δx)·F_k(G), где F_k — невязка стационарного закона
    /// сегмента при нулевом перепаде и замороженных свойствах, поэтому стационарный профиль — точное равновесие.
    /// </para>
    /// <para>
    /// Источник интегрируется вдоль характеристики по трапеции (МХ2): ½Δt·(s(G_осн) + s(G_нов)), а s(G_нов)
    /// линеаризуется около расхода принятого слоя G⁰ в той же точке: s(G) ≈ s(G⁰) + s′(G⁰)·(G − G⁰). Тогда
    /// C⁺: p + R_л·G = P⁺ и C⁻: p − R_п·G = P⁻ с сопротивлениями R = (c/S)·(1 − ½Δt·s′(G⁰)) сегментов слева и
    /// справа. Учёт трения имеет второй порядок по Δx и Δt (часть 4 этапа 4.1); итераций нет, замыкания концов
    /// остаются линейными. При c·Δt/Δx &lt; 1 — а <see cref="GetMaxTimeStep"/> учитывает |u|, поэтому так всегда при
    /// ненулевом расходе — интерполяция в основании добавляет ошибку первого порядка, и на мелких сетках общий порядок
    /// схемы первый. На ступеньке расхода конец отвечает сопротивлением R, а не c/S: амплитуда скачка завышена на
    /// долю ½Δt·|s′| — потерю на трение в сегменте, отнесённую к (c/S)·G.
    /// </para>
    /// Затраты O(N): на точку — четыре вычисления стационарного закона сегмента.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Также если сопротивление характеристики неконечно или не положительно (s′ &gt; 0 при нефизичном законе).
    /// </exception>
    public WaveClosures PrepareStep(double timeStep)
    {
        RequireFrozen();
        if (!double.IsFinite(timeStep) || timeStep <= 0 || timeStep > GetMaxTimeStep())
            throw new ArgumentOutOfRangeException(nameof(timeStep), timeStep,
                "Шаг по времени должен быть положительным и не больше допустимого по условию Куранта.");

        _isPrepared = false;
        var last = SegmentCount;
        for (var i = 1; i < last; i++)
        {
            var (forward, left) = Forward(i, timeStep);
            var (backward, right) = Backward(i, timeStep);
            var flow = (forward - backward) / (left + right);
            var pressure = (right * forward + left * backward) / (left + right);
            if (!double.IsFinite(pressure) || pressure <= 0 || !double.IsFinite(flow))
                throw new InvalidOperationException(
                    $"В точке {i} волновой трубы {_pipe.Id} получено недопустимое давление {pressure} Па или расход {flow} кг/с.");
            _workPressures[i] = pressure;
            _workFlows[i] = flow;
        }

        var (inletInvariant, inletResistance) = Backward(0, timeStep);
        var (outletInvariant, outletResistance) = Forward(last, timeStep);
        if (!double.IsFinite(inletInvariant) || !double.IsFinite(outletInvariant))
            throw new InvalidOperationException($"Инварианты концов волновой трубы {_pipe.Id} неконечны.");
        _isPrepared = true;
        return new WaveClosures(inletInvariant, inletResistance, outletInvariant, outletResistance);
    }

    /// <summary>Инвариант P⁺ и сопротивление R C⁺ точки i по основанию в сегменте i − 1: p + R·G = P⁺.</summary>
    private (double Invariant, double Resistance) Forward(int point, double timeStep)
    {
        var segment = point - 1;
        var (pressure, flow) = Foot(point, point - 1, segment, timeStep);
        var (impulse, resistance) = Characteristic(point, segment, flow, timeStep);
        return (pressure + impulse, resistance);
    }

    /// <summary>Инвариант P⁻ и сопротивление R C⁻ точки i по основанию в сегменте i: p − R·G = P⁻.</summary>
    private (double Invariant, double Resistance) Backward(int point, double timeStep)
    {
        var segment = point;
        var (pressure, flow) = Foot(point, point + 1, segment, timeStep);
        var (impulse, resistance) = Characteristic(point, segment, flow, timeStep);
        return (pressure - impulse, resistance);
    }

    /// <summary>
    /// Слагаемое инварианта (c/S)·(G_осн + ½Δt·s(G_осн) + ½Δt·(s(G⁰) − s′(G⁰)·G⁰)), Па, и сопротивление
    /// (c/S)·(1 − ½Δt·s′(G⁰)), Па·с/кг, характеристики точки по сегменту; G⁰ — расход принятого слоя в точке.
    /// </summary>
    private (double Impulse, double Resistance) Characteristic(int point, int segment, double footFlow,
        double timeStep)
    {
        var wave = _waveSpeeds[segment] / _area;
        var half = 0.5 * timeStep;
        var accepted = _massFlowRates[point];
        var (footSource, _) = Source(segment, footFlow);
        var (source, slope) = Source(segment, accepted);
        var resistance = wave * (1 - half * slope);
        if (!double.IsFinite(resistance) || resistance <= 0)
            throw new InvalidOperationException(
                $"Сопротивление характеристики в точке {point} волновой трубы {_pipe.Id} недопустимо: {resistance} Па·с/кг.");
        return (wave * (footFlow + half * footSource + half * (source - slope * accepted)), resistance);
    }

    private (double Pressure, double Flow) Foot(int point, int neighbour, int segment, double timeStep)
    {
        var share = _waveSpeeds[segment] * timeStep / _segmentLength;
        return (_pressures[point] + share * (_pressures[neighbour] - _pressures[point]),
            _massFlowRates[point] + share * (_massFlowRates[neighbour] - _massFlowRates[point]));
    }

    /// <summary>
    /// Источник уравнения импульса на сегменте, кг/с², и его производная по расходу, 1/с: гравитация и трение
    /// стационарного закона.
    /// </summary>
    private (double Value, double Slope) Source(int segment, double flow)
    {
        var law = MassFlowLaws.Pipe(0, flow, _frozenStates[segment], _diameter, _segmentLength,
            _roughness, _heights[segment + 1] - _heights[segment], _resistanceMultiplier);
        var scale = _area / _segmentLength;
        return (scale * law.Factor, scale * law.FlowRateDerivative);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Обмен слоёв — обмен ссылок, затраты O(1). <see cref="PipeModel.InletFlow"/> и <see cref="PipeModel.OutletFlow"/> получают
    /// давления и расходы концов при прежних составе и температуре.
    /// </remarks>
    /// <exception cref="ArgumentException">Неконечное значение или неположительное давление.</exception>
    public void CompleteStep(double inletPressure, double inletMassFlowRate, double outletPressure, double outletMassFlowRate)
    {
        if (!_isPrepared || !IsFrozen)
            throw new InvalidOperationException("Шаг волновой трубы не подготовлен.");
        Guard.IsTrue(double.IsFinite(inletPressure) && inletPressure > 0, nameof(inletPressure));
        Guard.IsTrue(double.IsFinite(outletPressure) && outletPressure > 0, nameof(outletPressure));
        Guard.IsTrue(double.IsFinite(inletMassFlowRate), nameof(inletMassFlowRate));
        Guard.IsTrue(double.IsFinite(outletMassFlowRate), nameof(outletMassFlowRate));

        _workPressures[0] = inletPressure;
        _workFlows[0] = inletMassFlowRate;
        _workPressures[SegmentCount] = outletPressure;
        _workFlows[SegmentCount] = outletMassFlowRate;
        (_pressures, _workPressures) = (_workPressures, _pressures);
        (_massFlowRates, _workFlows) = (_workFlows, _massFlowRates);
        _maxTimeStep = double.NaN;
        _pipe.InletFlow = _pipe.InletFlow with { Pressure = inletPressure, MassFlowRate = inletMassFlowRate };
        _pipe.OutletFlow = _pipe.OutletFlow with { Pressure = outletPressure, MassFlowRate = outletMassFlowRate };
        _isPrepared = false;
    }
}
