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
/// Волновую расчётную трубу создаёт <see cref="CreateCalculation"/>; после её заморозки профиль описания — принятый
/// слой этой волновой трубы (<see cref="HasWaveProfile"/>), пока новый стационарный профиль или его очистка не
/// вернут описанию собственный профиль.
/// </remarks>
public sealed class PipeModel : IPipeArc, IHydraulicSolver, IZeroFlowLinearization, ISegmentedArc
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
    public IReadOnlyList<double> Pressures => (double[])ProfilePressures.Clone();

    /// <summary>
    /// Массовые расходы в N+1 точках принятого слоя, кг/с: на концах — расход соседнего сегмента,
    /// во внутренних точках — среднее соседних сегментов. Пусто до первого <see cref="SetSteadyProfile"/>.
    /// Возвращает копию, снятую в момент вызова (O(N)); последующие шаги её не меняют.
    /// </summary>
    public IReadOnlyList<double> MassFlowRates => (double[])ProfilePointFlows.Clone();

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
        return ProfilePressures[point];
    }

    /// <inheritdoc/>
    /// <remarks>У замороженной волновой трубы — среднее расходов концов сегмента в принятом слое.</remarks>
    public double GetSegmentMassFlowRate(int segment)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        RequireProfile();
        if (WaveSource is { } wave)
            return (wave.AcceptedFlows[segment] + wave.AcceptedFlows[segment + 1]) / 2;
        return _segmentFlow[segment];
    }

    internal void RequireProfile()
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
        WaveSource = null;
    }

    /// <inheritdoc/>
    /// <remarks>Очищает <see cref="Pressures"/> и <see cref="MassFlowRates"/> и снимает заморозку волновой трубы.</remarks>
    public void ClearProfile()
    {
        _pressures = [];
        _massFlowRates = [];
        _segmentFlow = [];
        _hasProfile = false;
        WaveSource = null;
    }

    /// <inheritdoc/>
    public bool HasWaveProfile => WaveSource is not null;

    /// <inheritdoc/>
    /// <remarks>
    /// Стационарный расчёт и квазистационарная труба в волновом расчёте — стационарная труба на сетке геометрии;
    /// волновая труба в волновом расчёте — метод характеристик на сетке геометрии.
    /// </remarks>
    public object CreateCalculation(CalculationKind kind)
    {
        Guard.IsTrue(Enum.IsDefined(kind), nameof(kind));
        return kind == CalculationKind.Wave && Mode == PipeMode.Wave ? new WavePipe(this) : new SteadyPipe(this);
    }

    /// <summary>Волновая труба, принятый слой которой сейчас профиль описания, или <see langword="null"/>.</summary>
    internal WavePipe? WaveSource { get; set; }

    /// <summary>Давления текущего профиля в точках, Па; массив не копируется.</summary>
    internal double[] ProfilePressures => WaveSource?.AcceptedPressures ?? _pressures;

    /// <summary>Расходы текущего профиля в точках, кг/с; массив не копируется.</summary>
    internal double[] ProfilePointFlows => WaveSource?.AcceptedFlows ?? _massFlowRates;

    internal double Diameter => _diameter;

    internal double Area => _area;

    internal double Roughness => _roughness;

    internal double SegmentLength => _segmentLength;

    internal double ResistanceMultiplier => _resistanceMultiplier;

    internal double[] HeightArray => _heights;
}
