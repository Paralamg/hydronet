using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Модель трубы постоянного диаметра с пользовательской сеткой равных сегментов.</summary>
/// <remarks>
/// Число сегментов N = ⌈L/Δxзад⌉ (не меньше 1), фактический шаг Δx = L/N. Закон каждого сегмента —
/// стационарный закон трубы; свойства среды вычисляются при среднем абсолютном давлении концов сегмента,
/// состав и температура берутся из <see cref="InletFlow"/>. Давление и расход профиля хранятся
/// в слое, заданном <see cref="SetSteadyProfile"/>.
/// В волновом режиме после <see cref="FreezeProperties"/> профиль становится принятым слоем метода
/// характеристик (см. <see cref="IWaveArc"/>), второй слой — рабочий буфер шага. Замороженные состояния среды
/// принадлежат только этой трубе.
/// </remarks>
public sealed class PipeModel : IPipeArc, IHydraulicSolver, IZeroFlowLinearization, ISegmentedArc, IWaveArc
{
    /// <summary>Максимально допустимое число сегментов сетки трубы.</summary>
    public const int MaxSegmentCount = int.MaxValue / 4;

    private readonly double _diameter;
    private readonly double _area;
    private readonly double _length;
    private readonly double _roughness;
    private readonly double _segmentLength;
    private readonly double _resistanceMultiplier;
    private readonly double[] _coordinates;
    private readonly double[] _heights;
    private double[] _pressures = [];
    private double[] _massFlowRates = [];
    private double[] _segmentFlow = [];
    private bool _hasProfile;
    private IFluidState[] _frozenStates = [];
    private double[] _waveSpeeds = [];
    private double[] _workPressures = [];
    private double[] _workFlows = [];
    private bool _isFrozen;
    private bool _isPrepared;

    /// <summary>Шаг Куранта принятого слоя, с; NaN — ещё не вычислен для текущего слоя.</summary>
    private double _maxTimeStep = double.NaN;

    /// <summary>Создаёт секцию трубы из одного сегмента с законом сопротивления Исаева и переходом Данлопа.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="length">Длина секции, м.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="equivalentRoughness">Эквивалентная шероховатость, м.</param>
    /// <param name="elevationDifference">Отметка конца минус отметка начала, м.</param>
    /// <param name="resistanceMultiplier">Безразмерный множитель коэффициента сопротивления.</param>
    public PipeModel(long id, double length, double diameter, double equivalentRoughness,
        double elevationDifference, double resistanceMultiplier = 1.0)
        : this(id, new PipeGeometry(length, diameter, equivalentRoughness, length,
            [new ElevationPoint(0, 0), new ElevationPoint(length, elevationDifference)]),
            PipeMode.QuasiSteady, null, resistanceMultiplier)
    {
    }

    /// <summary>Создаёт трубу с сеткой и профилем высот.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="geometry">Геометрия и заданный шаг сетки.</param>
    /// <param name="mode">Режим расчёта трубы.</param>
    /// <param name="wall">Параметры стенки; необязательны для сквозной модели.</param>
    /// <param name="resistanceMultiplier">Безразмерный множитель коэффициента сопротивления.</param>
    /// <exception cref="ArgumentException">Параметры геометрии, стенки или режима недопустимы, в том числе число сегментов превышает <see cref="MaxSegmentCount"/>.</exception>
    /// <remarks>Затраты O(N + K) на построение сетки и интерполяцию высот по K точкам профиля.</remarks>
    public PipeModel(long id, PipeGeometry geometry, PipeMode mode = PipeMode.QuasiSteady,
        PipeWall? wall = null, double resistanceMultiplier = 1.0)
    {
        Guard.IsNotNull(geometry);
        Guard.IsTrue(double.IsFinite(geometry.Length) && geometry.Length > 0, nameof(geometry));
        Guard.IsTrue(double.IsFinite(geometry.Diameter) && geometry.Diameter > 0, nameof(geometry));
        Guard.IsTrue(double.IsFinite(geometry.EquivalentRoughness) && geometry.EquivalentRoughness >= 0, nameof(geometry));
        Guard.IsTrue(double.IsFinite(geometry.SegmentLength) && geometry.SegmentLength > 0, nameof(geometry));
        Guard.IsTrue(double.IsFinite(resistanceMultiplier) && resistanceMultiplier > 0, nameof(resistanceMultiplier));
        Guard.IsTrue(Enum.IsDefined(mode), nameof(mode));
        if (wall is not null)
        {
            Guard.IsTrue(double.IsFinite(wall.Thickness) && wall.Thickness > 0, nameof(wall));
            Guard.IsTrue(double.IsFinite(wall.YoungModulus) && wall.YoungModulus > 0, nameof(wall));
            Guard.IsTrue(double.IsFinite(wall.PoissonRatio) && wall.PoissonRatio >= 0 && wall.PoissonRatio <= 0.5, nameof(wall));
        }

        var elevations = geometry.Elevations;
        Guard.IsNotNull(elevations);
        Guard.IsTrue(elevations.Count >= 2, nameof(geometry));
        Guard.IsTrue(elevations[0].Coordinate == 0, nameof(geometry));
        Guard.IsTrue(elevations[^1].Coordinate == geometry.Length, nameof(geometry));
        for (var i = 0; i < elevations.Count; i++)
        {
            Guard.IsTrue(double.IsFinite(elevations[i].Coordinate) && double.IsFinite(elevations[i].Height), nameof(geometry));
            Guard.IsTrue(i == 0 || elevations[i].Coordinate > elevations[i - 1].Coordinate, nameof(geometry));
        }

        Id = id;
        Mode = mode;
        Wall = wall;
        _diameter = geometry.Diameter;
        _area = Math.PI * _diameter * _diameter / 4.0;
        _length = geometry.Length;
        _roughness = geometry.EquivalentRoughness;
        _resistanceMultiplier = resistanceMultiplier;

        var rawCount = Math.Ceiling(_length / geometry.SegmentLength - 1e-12);
        Guard.IsTrue(rawCount <= MaxSegmentCount, nameof(geometry));
        var count = Math.Max(1, (int)rawCount);
        SegmentCount = count;
        _segmentLength = _length / count;
        _coordinates = new double[count + 1];
        _heights = new double[count + 1];
        var interval = 0;
        for (var i = 0; i <= count; i++)
        {
            var x = i == count ? _length : i * _segmentLength;
            _coordinates[i] = x;
            while (interval < elevations.Count - 2 && x > elevations[interval + 1].Coordinate)
                interval++;
            var (a, b) = (elevations[interval], elevations[interval + 1]);
            _heights[i] = i == count ? b.Height
                : a.Height + (b.Height - a.Height) * (x - a.Coordinate) / (b.Coordinate - a.Coordinate);
        }
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <summary>Режим расчёта трубы.</summary>
    public PipeMode Mode { get; }

    /// <summary>Параметры стенки или <see langword="null"/>, если не заданы.</summary>
    public PipeWall? Wall { get; }

    /// <inheritdoc/>
    public int SegmentCount { get; }

    /// <summary>Координаты N+1 точек сетки от начала трубы, м.</summary>
    public IReadOnlyList<double> Coordinates => _coordinates;

    /// <summary>Высотные отметки N+1 точек сетки, м.</summary>
    public IReadOnlyList<double> Heights => _heights;

    /// <summary>
    /// Давления в N+1 точках принятого слоя, Па. Пусто до первого <see cref="SetSteadyProfile"/>.
    /// Возвращает копию, снятую в момент вызова (O(N)); последующие шаги её не меняют.
    /// </summary>
    public IReadOnlyList<double> Pressures => (double[])_pressures.Clone();

    /// <summary>
    /// Массовые расходы в N+1 точках принятого слоя, кг/с: на концах — расход соседнего сегмента,
    /// во внутренних точках — среднее соседних сегментов. Пусто до первого <see cref="SetSteadyProfile"/>.
    /// Возвращает копию, снятую в момент вызова (O(N)); последующие шаги её не меняют.
    /// </summary>
    public IReadOnlyList<double> MassFlowRates => (double[])_massFlowRates.Clone();

    /// <inheritdoc/>
    public bool HasProfile => _hasProfile;

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    private IFluidState MeanState => InletFlow.StateAt(InletFlow.Pressure * 0.5 + OutletFlow.Pressure * 0.5);

    private IFluidState SegmentState(double inletPressure, double outletPressure) =>
        InletFlow.StateAt(inletPressure * 0.5 + outletPressure * 0.5);

    private void RequireSingleSegment()
    {
        if (SegmentCount != 1)
            throw new InvalidOperationException("Закон всей трубы доступен только при одном сегменте; используйте ISegmentedArc.");
    }

    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale)
    {
        RequireSingleSegment();
        return ZeroFlowSlope(MeanState, pressureScale);
    }

    /// <inheritdoc/>
    public double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        return ZeroFlowSlope(SegmentState(inletPressure, outletPressure), pressureScale);
    }

    private double ZeroFlowSlope(IFluidState state, double pressureScale)
    {
        // При |Re| < 1 берём секущую квадратичного участка, выше — наклон ламинарной ветви.
        var factor = 64 * state.Density * _segmentLength * _resistanceMultiplier / (2 * _diameter);
        var velocity = Math.Min(Math.Sqrt(pressureScale / factor), state.KinematicViscosity / _diameter);
        return -factor * velocity / (_area * state.Density);
    }

    /// <summary>Вычисляет невязку перепада давления и аналитические производные для трубы из одного сегмента.</summary>
    /// <remarks>
    /// Расход берётся из <see cref="InletFlow"/>. Стационарный решатель задаёт одинаковые расходы
    /// на обоих концах. При нулевом расходе производная по расходу равна нулю.
    /// В точке |Re| = 1 используется производная со стороны больших |Re|.
    /// </remarks>
    /// <exception cref="InvalidOperationException">В трубе больше одного сегмента.</exception>
    public ArcParameters SolveHydraulic()
    {
        RequireSingleSegment();
        return SolveSegment(0, InletFlow.Pressure, OutletFlow.Pressure, InletFlow.MassFlowRate);
    }

    /// <inheritdoc/>
    /// <remarks>Свойства среды берутся при среднем давлении концов сегмента. Затраты O(1).</remarks>
    public ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        return MassFlowLaws.Pipe(inletPressure - outletPressure, massFlowRate,
            SegmentState(inletPressure, outletPressure), _diameter, _segmentLength, _roughness,
            _heights[segment + 1] - _heights[segment], _resistanceMultiplier);
    }

    /// <inheritdoc/>
    public double GetPointPressure(int point)
    {
        Guard.IsInRange(point, 0, SegmentCount + 1);
        RequireProfile();
        return _pressures[point];
    }

    /// <inheritdoc/>
    /// <remarks>У замороженной волновой трубы — среднее расходов концов сегмента в принятом слое.</remarks>
    public double GetSegmentMassFlowRate(int segment)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        RequireProfile();
        return _isFrozen ? (_massFlowRates[segment] + _massFlowRates[segment + 1]) / 2 : _segmentFlow[segment];
    }

    private void RequireProfile()
    {
        if (!_hasProfile)
            throw new InvalidOperationException("Профиль трубы не задан.");
    }

    /// <inheritdoc/>
    /// <remarks>Снимает заморозку волновой трубы: новый стационарный профиль — новое начальное состояние.</remarks>
    /// <exception cref="ArgumentException">Неверное число значений, нечисловые значения или неположительное давление.</exception>
    public void SetSteadyProfile(IReadOnlyList<double> pointPressures, IReadOnlyList<double> segmentMassFlowRates)
    {
        Guard.IsNotNull(pointPressures);
        Guard.IsNotNull(segmentMassFlowRates);
        Guard.IsTrue(pointPressures.Count == SegmentCount + 1, nameof(pointPressures));
        Guard.IsTrue(segmentMassFlowRates.Count == SegmentCount, nameof(segmentMassFlowRates));
        Guard.IsTrue(pointPressures.All(p => double.IsFinite(p) && p > 0), nameof(pointPressures));
        Guard.IsTrue(segmentMassFlowRates.All(double.IsFinite), nameof(segmentMassFlowRates));

        var pressures = pointPressures.ToArray();
        var segmentFlow = segmentMassFlowRates.ToArray();
        var pointFlow = new double[SegmentCount + 1];
        pointFlow[0] = segmentFlow[0];
        pointFlow[SegmentCount] = segmentFlow[^1];
        for (var i = 1; i < SegmentCount; i++)
            pointFlow[i] = (segmentFlow[i - 1] + segmentFlow[i]) / 2;

        _pressures = pressures;
        _segmentFlow = segmentFlow;
        _massFlowRates = pointFlow;
        _hasProfile = true;
        Unfreeze();
    }

    /// <inheritdoc/>
    /// <remarks>Очищает <see cref="Pressures"/> и <see cref="MassFlowRates"/> и снимает заморозку волновой трубы.</remarks>
    public void ClearProfile()
    {
        _pressures = [];
        _massFlowRates = [];
        _segmentFlow = [];
        _hasProfile = false;
        Unfreeze();
    }

    private void Unfreeze()
    {
        _frozenStates = [];
        _waveSpeeds = [];
        _workPressures = [];
        _workFlows = [];
        _isFrozen = false;
        _isPrepared = false;
    }

    /// <inheritdoc/>
    public bool HasWaveProfile => IsFrozen;

    /// <inheritdoc/>
    /// <remarks>
    /// Стационарный расчёт и квазистационарная труба в волновом расчёте — стационарная труба на сетке геометрии;
    /// волновая труба в волновом расчёте — метод характеристик на сетке геометрии.
    /// </remarks>
    public object CreateCalculation(CalculationKind kind)
    {
        Guard.IsTrue(Enum.IsDefined(kind), nameof(kind));
        return kind == CalculationKind.Wave && Mode == PipeMode.Wave ? this : new SteadyPipe(this);
    }

    /// <inheritdoc/>
    public bool IsWave => Mode == PipeMode.Wave;

    /// <inheritdoc/>
    /// <remarks>
    /// <see cref="SetSteadyProfile"/> и <see cref="ClearProfile"/> снимают заморозку. Пока труба заморожена,
    /// снимки графа не сохраняют и не восстанавливают её профиль: откат шага выполняют два слоя.
    /// </remarks>
    public bool IsFrozen => _isFrozen;

    /// <inheritdoc/>
    /// <remarks>
    /// На каждом сегменте создаётся собственное состояние среды при среднем давлении его концов (состав
    /// и температура — из <see cref="InletFlow"/>) и скорость волны по <see cref="Wall"/>. Затраты O(N)
    /// вычислений свойств. При ошибке прежняя заморозка не меняется.
    /// </remarks>
    public void FreezeProperties()
    {
        if (!IsWave)
            throw new InvalidOperationException("Заморозка свойств доступна только волновой трубе.");
        RequireProfile();

        var model = InletFlow.PropertiesModel;
        var mixture = InletFlow.Mixture;
        if (model is null || mixture is null)
            throw new InvalidOperationException("Для заморозки свойств требуются состав и привязка к модели среды на входе трубы.");

        var states = new IFluidState[SegmentCount];
        var speeds = new double[SegmentCount];
        for (var k = 0; k < SegmentCount; k++)
        {
            var state = model.CreateState(mixture, _pressures[k] * 0.5 + _pressures[k + 1] * 0.5, InletFlow.Temperature);
            speeds[k] = WaveSpeed.Compute(state, _diameter, Wall);
            // Свойства вычисляются сейчас: на шагах модель свойств не вызывается.
            _ = state.KinematicViscosity;
            states[k] = state;
        }

        _frozenStates = states;
        _waveSpeeds = speeds;
        _pressures = _pressures.ToArray();
        _massFlowRates = _massFlowRates.ToArray();
        _workPressures = new double[SegmentCount + 1];
        _workFlows = new double[SegmentCount + 1];
        _isFrozen = true;
        _isPrepared = false;
        _maxTimeStep = double.NaN;
    }

    private void RequireFrozen()
    {
        if (!_isFrozen)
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
                    $"В точке {i} волновой трубы {Id} получено недопустимое давление {pressure} Па или расход {flow} кг/с.");
            _workPressures[i] = pressure;
            _workFlows[i] = flow;
        }

        var (inletInvariant, inletResistance) = Backward(0, timeStep);
        var (outletInvariant, outletResistance) = Forward(last, timeStep);
        if (!double.IsFinite(inletInvariant) || !double.IsFinite(outletInvariant))
            throw new InvalidOperationException($"Инварианты концов волновой трубы {Id} неконечны.");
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
                $"Сопротивление характеристики в точке {point} волновой трубы {Id} недопустимо: {resistance} Па·с/кг.");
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
    /// Обмен слоёв — обмен ссылок, затраты O(1). <see cref="InletFlow"/> и <see cref="OutletFlow"/> получают
    /// давления и расходы концов при прежних составе и температуре.
    /// </remarks>
    /// <exception cref="ArgumentException">Неконечное значение или неположительное давление.</exception>
    public void CompleteStep(double inletPressure, double inletMassFlowRate, double outletPressure, double outletMassFlowRate)
    {
        if (!_isPrepared)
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
        InletFlow = InletFlow with { Pressure = inletPressure, MassFlowRate = inletMassFlowRate };
        OutletFlow = OutletFlow with { Pressure = outletPressure, MassFlowRate = outletMassFlowRate };
        _isPrepared = false;
    }
}
