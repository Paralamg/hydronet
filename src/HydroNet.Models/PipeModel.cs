using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>
/// Описание трубы постоянного диаметра с пользовательской сеткой равных сегментов и последним профилем расчёта.
/// </summary>
/// <remarks>
/// Расчётную трубу на расчёт создаёт <see cref="CreateCalculation"/> по режиму расчёта и режиму трубы.
/// Число сегментов N = ⌈L/Δxзад⌉ (не меньше 1), фактический шаг Δx = L/N. Закон каждого сегмента —
/// стационарный закон трубы; свойства среды вычисляются при среднем абсолютном давлении концов сегмента,
/// состав и температура берутся из <see cref="InletFlow"/>. Давление и расход профиля хранятся
/// в слое, заданном <see cref="SetSteadyProfile"/>.
/// Волновую расчётную трубу создаёт <see cref="CreateCalculation"/>; после её заморозки профиль описания — принятый
/// слой этой волновой трубы (<see cref="HasWaveProfile"/>), пока новый стационарный профиль или его очистка не
/// вернут описанию собственный профиль.
/// </remarks>
public sealed class PipeModel : IPipeArc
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
    /// Координаты точек текущего профиля (<see cref="Pressures"/>, <see cref="MassFlowRates"/>) от начала трубы, м:
    /// <see cref="Coordinates"/> у стационарного профиля, точки волновой сетки у волнового (<see cref="HasWaveProfile"/>).
    /// Возвращает копию.
    /// </summary>
    public IReadOnlyList<double> ProfileCoordinates => (double[])ProfileCoordinateArray.Clone();

    /// <summary>
    /// Давления в точках <see cref="ProfileCoordinates"/> принятого слоя, Па. Пусто до первого <see cref="SetSteadyProfile"/>.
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
    public bool PreservesFluid => true;

    /// <inheritdoc/>
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    private IFluidState SegmentState(double inletPressure, double outletPressure) =>
        InletFlow.StateAt(inletPressure * 0.5 + outletPressure * 0.5);

    /// <inheritdoc cref="ISegmentedArc.GetSegmentZeroFlowSlope"/>
    internal double GetSegmentZeroFlowSlope(int segment, double inletPressure, double outletPressure, double pressureScale)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        return ZeroFlowSlope(SegmentState(inletPressure, outletPressure), pressureScale, _diameter, _area, _segmentLength,
            _resistanceMultiplier);
    }

    /// <summary>
    /// Наклон закона сегмента по расходу около нулевого расхода, Па·с/кг: при |Re| &lt; 1 — секущая квадратичного
    /// участка до перепада <paramref name="pressureScale"/>, выше — наклон ламинарной ветви.
    /// </summary>
    internal static double ZeroFlowSlope(IFluidState state, double pressureScale, double diameter, double area,
        double length, double resistanceMultiplier)
    {
        var factor = 64 * state.Density * length * resistanceMultiplier / (2 * diameter);
        var velocity = Math.Min(Math.Sqrt(pressureScale / factor), state.KinematicViscosity / diameter);
        return -factor * velocity / (area * state.Density);
    }

    /// <inheritdoc cref="ISegmentedArc.SolveSegment"/>
    /// <remarks>Свойства среды берутся при среднем давлении концов сегмента. Затраты O(1).</remarks>
    internal ArcParameters SolveSegment(int segment, double inletPressure, double outletPressure, double massFlowRate)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        return MassFlowLaws.Pipe(inletPressure - outletPressure, massFlowRate,
            SegmentState(inletPressure, outletPressure), _diameter, _segmentLength, _roughness,
            _heights[segment + 1] - _heights[segment], _resistanceMultiplier);
    }

    /// <inheritdoc cref="ISegmentedArc.GetPointPressure"/>
    internal double GetPointPressure(int point)
    {
        Guard.IsInRange(point, 0, SegmentCount + 1);
        RequireProfile();
        if (WaveSource is { } wave)
            return wave.PressureAt(_coordinates[point]);
        return _pressures[point];
    }

    /// <inheritdoc cref="ISegmentedArc.GetSegmentMassFlowRate"/>
    /// <remarks>
    /// Если профиль — принятый слой волновой трубы, среднее расходов этого слоя, интерполированных в концы сегмента.
    /// </remarks>
    internal double GetSegmentMassFlowRate(int segment)
    {
        Guard.IsInRange(segment, 0, SegmentCount);
        RequireProfile();
        if (WaveSource is { } wave)
            return (wave.FlowAt(_coordinates[segment]) + wave.FlowAt(_coordinates[segment + 1])) / 2;
        return _segmentFlow[segment];
    }

    internal void RequireProfile()
    {
        if (!_hasProfile)
            throw new InvalidOperationException("Профиль трубы не задан.");
    }

    /// <inheritdoc cref="ISegmentedArc.SetSteadyProfile"/>
    /// <remarks>Волновая труба, принятый слой которой был профилем, перестаёт быть замороженной: новый стационарный профиль — новое начальное состояние.</remarks>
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

    /// <inheritdoc cref="ISegmentedArc.ClearProfile"/>
    /// <remarks>Очищает <see cref="Pressures"/> и <see cref="MassFlowRates"/>; волновая труба, принятый слой которой был профилем, перестаёт быть замороженной.</remarks>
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
    /// волновая труба в волновом расчёте — <see cref="WavePipe"/> на собственной сетке под шаг расчёта.
    /// </remarks>
    public object CreateCalculation(CalculationKind kind)
    {
        Guard.IsTrue(Enum.IsDefined(kind), nameof(kind));
        return kind == CalculationKind.Wave && Mode == PipeMode.Wave ? new WavePipe(this) : new SteadyPipe(this);
    }

    /// <summary>Волновая труба, принятый слой которой сейчас профиль описания, или <see langword="null"/>.</summary>
    internal WavePipe? WaveSource { get; set; }

    // Стационарная запись заменяет массивы целиком и не меняет слой прежнего источника.
    internal sealed record Profile(double[] Pressures, double[] PointFlows, double[] SegmentFlows, WavePipe? Source);

    internal Profile CaptureProfile() => new(_pressures, _massFlowRates, _segmentFlow, WaveSource);

    internal void RestoreProfile(Profile profile)
    {
        _pressures = profile.Pressures;
        _massFlowRates = profile.PointFlows;
        _segmentFlow = profile.SegmentFlows;
        WaveSource = profile.Source;
        _hasProfile = _pressures.Length > 0;
    }

    /// <summary>Давления текущего профиля в точках, Па; массив не копируется.</summary>
    internal double[] ProfilePressures => WaveSource?.AcceptedPressures ?? _pressures;

    /// <summary>Расходы текущего профиля в точках, кг/с; массив не копируется.</summary>
    internal double[] ProfilePointFlows => WaveSource?.AcceptedFlows ?? _massFlowRates;

    /// <summary>Координаты точек текущего профиля, м; массив не копируется.</summary>
    internal double[] ProfileCoordinateArray => WaveSource?.Coordinates ?? _coordinates;

    internal double Length => _length;

    internal double Diameter => _diameter;

    internal double Area => _area;

    internal double Roughness => _roughness;

    internal double SegmentLength => _segmentLength;

    internal double ResistanceMultiplier => _resistanceMultiplier;

    internal double[] HeightArray => _heights;
}
