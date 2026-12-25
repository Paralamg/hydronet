using System.Globalization;
using System.Text;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Network;

/// <summary>Расчётный граф одного режима и связь его номеров с именами описания.</summary>
/// <remarks>
/// Номера и порядок узлов и дуг определяются именами и не зависят от порядка объектов в описании. Каждый вызов
/// <see cref="Build"/> создаёт новые модели.
/// </remarks>
public sealed class PipelineNetwork
{
    // Solver messages mix ids with counters and limits, which stay below this value.
    private const long FirstId = 100_001;

    // Shorter pieces of a pipe make no sense for a sensor location and spoil the grid.
    private const double MinSectionLength = 1;

    private readonly Dictionary<string, long> _nodeIds = [];
    private readonly Dictionary<string, IReadOnlyList<long>> _arcIds = [];
    private readonly Dictionary<string, long> _sensorNodeIds = [];
    private readonly Dictionary<long, string> _names = [];
    private readonly Dictionary<string, OilMixture> _oils = [];
    private long _nextId = FirstId;

    private PipelineNetwork(PipelineDescription description, OperatingRegime regime)
    {
        Regime = regime;
        var passports = Sorted(description.Oils, oil => oil.Name).Select((oil, index) => (oil.Name, Passport: oil.ToPassport(index + 1)))
            .ToArray();
        Properties = new OilPropertiesModel(passports.Select(oil => oil.Passport));
        foreach (var (name, passport) in passports)
            _oils.Add(name, new OilMixture([(passport, 1)]));

        AddNodes(description);
        foreach (var pipe in Sorted(description.Pipes, pipe => pipe.Name))
            AddPipe(pipe, description.Sensors);
        foreach (var equipment in Sorted(description.Equipment, equipment => equipment.Name))
            AddEquipment(equipment);
        foreach (var sensor in description.Sensors)
            if (sensor.Location is SensorLocation.AtNode { Node: var node })
                _sensorNodeIds.Add(sensor.Tag, _nodeIds[node]);
    }

    /// <summary>Строит граф режима.</summary>
    /// <param name="project">Проверенное описание.</param>
    /// <param name="regime">Имя режима.</param>
    /// <remarks>
    /// Труба делится в местах датчиков; место ближе 1 м к концу трубы или к соседнему датчику сливается с ним.
    /// Объёмный расход границы переводится в массовый по плотности при стандартных условиях: рабочую плотность уточняет
    /// стационарный расчёт. Затраты пропорциональны размеру сети и сетки труб.
    /// </remarks>
    /// <exception cref="ArgumentException">Режима нет; в сообщении перечислены имеющиеся.</exception>
    public static PipelineNetwork Build(PipelineProject project, string regime)
    {
        Guard.IsNotNull(project);
        Guard.IsNotNull(regime);
        // The name may come from a macOS file name in Unicode form D.
        var name = regime.Normalize(NormalizationForm.FormC);
        var found = project.Regimes.FirstOrDefault(item => item.Name.Normalize(NormalizationForm.FormC) == name);
        if (found is null)
        {
            var available = project.Regimes.Count == 0
                ? "в проекте нет режимов"
                : $"имеются: {string.Join(", ", project.Regimes.Select(item => item.Name).Order(StringComparer.Ordinal))}";
            throw new ArgumentException($"Режим «{name}» не найден, {available}.");
        }

        return new PipelineNetwork(project.Description, found);
    }

    /// <summary>Граф с моделями узлов и дуг.</summary>
    public Graph Graph { get; } = new();

    /// <summary>Свойства нефтей проекта.</summary>
    public OilPropertiesModel Properties { get; }

    /// <summary>Номера узлов описания по именам.</summary>
    public IReadOnlyDictionary<string, long> NodeIds => _nodeIds;

    /// <summary>Номера дуг по именам: у трубы — секции от начала к концу, у оборудования — один номер.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> ArcIds => _arcIds;

    /// <summary>Номера узлов, в которых стоят датчики, по тегам.</summary>
    public IReadOnlyDictionary<string, long> SensorNodeIds => _sensorNodeIds;

    internal OperatingRegime Regime { get; }

    /// <summary>Имя узла, трубы или оборудования по номеру; у узла датчика внутри трубы — труба и километр.</summary>
    /// <param name="id">Номер узла или дуги графа.</param>
    /// <returns>Имя или <see langword="null"/>, если такого номера нет.</returns>
    public string? NameOf(long id) => _names.GetValueOrDefault(id);

    internal IFluidMixture Oil(string name) => _oils[name];

    private void AddNodes(PipelineDescription description)
    {
        // Offtakes have no oil of their own. The first supply only gives the initial density.
        var firstSupply = Sorted(Regime.Boundaries, pair => pair.Key).Select(pair => pair.Value.Supply).First(supply => supply is not null)!;
        foreach (var name in description.Nodes.Order(StringComparer.Ordinal))
        {
            var id = NewId(name);
            _nodeIds.Add(name, id);
            Graph.AddNode(Regime.Boundaries.TryGetValue(name, out var boundary)
                ? CreateBoundary(id, boundary, firstSupply.Oil)
                : new JunctionModel(id));
        }
    }

    private NodeModel CreateBoundary(long id, BoundaryCondition boundary, string defaultOil)
    {
        var supply = boundary.Supply;
        if (boundary.Quantity == BoundaryQuantity.AbsolutePressure)
            return supply is null
                ? ConsumerModel.FromPressure(id, boundary.Value)
                : ProducerModel.FromPressure(id, boundary.Value, _oils[supply.Oil], supply.Temperature);

        var flow = boundary.Quantity == BoundaryQuantity.MassFlowRate
            ? boundary.Value
            : boundary.Value * StandardDensity(_oils[supply?.Oil ?? defaultOil]);
        return supply is null
            ? ConsumerModel.FromMassFlowRate(id, flow)
            : ProducerModel.FromMassFlowRate(id, flow, _oils[supply.Oil], supply.Temperature);
    }

    internal double StandardDensity(IFluidMixture mixture) =>
        Properties.EvaluateDensity(mixture, StandardConditions.Pressure, StandardConditions.Temperature).Value;

    private void AddPipe(PipeDescription pipe, IReadOnlyList<SensorDescription> sensors)
    {
        var (start, end) = (pipe.Profile[0].Coordinate, pipe.Profile[^1].Coordinate);
        var cuts = new List<(double Position, long Node)> { (start, _nodeIds[pipe.From]) };
        var located = sensors
            .Select(sensor => (sensor.Tag, Location: sensor.Location as SensorLocation.OnPipe))
            .Where(sensor => sensor.Location?.Pipe == pipe.Name)
            .OrderBy(sensor => sensor.Location!.Position).ThenBy(sensor => sensor.Tag, StringComparer.Ordinal);
        foreach (var (tag, location) in located)
        {
            var position = location!.Position;
            var (toPrevious, toEnd) = (position - cuts[^1].Position, end - position);
            if (toEnd < MinSectionLength && toEnd <= toPrevious)
                _sensorNodeIds.Add(tag, _nodeIds[pipe.To]);
            else
            {
                if (toPrevious >= MinSectionLength)
                {
                    var id = NewId($"{pipe.Name}, {(position / 1000).ToString("0.###", CultureInfo.InvariantCulture)} км");
                    Graph.AddNode(new JunctionModel(id));
                    cuts.Add((position, id));
                }

                _sensorNodeIds.Add(tag, cuts[^1].Node);
            }
        }

        cuts.Add((end, _nodeIds[pipe.To]));
        var ids = new List<long>();
        for (var i = 1; i < cuts.Count; i++)
        {
            var id = NewId(pipe.Name);
            var profile = Slice(pipe.Profile, cuts[i - 1].Position, cuts[i].Position);
            var geometry = new PipeGeometry(profile[^1].Coordinate, pipe.InnerDiameter, pipe.Roughness, pipe.GridStep, profile);
            Graph.AddArc(new PipeModel(id, geometry, resistanceMultiplier: pipe.FrictionMultiplier),
                cuts[i - 1].Node, cuts[i].Node);
            ids.Add(id);
        }

        _arcIds.Add(pipe.Name, ids);
    }

    private static List<ElevationPoint> Slice(IReadOnlyList<ElevationPoint> profile, double from, double to)
    {
        var points = new List<ElevationPoint> { new(0, HeightAt(profile, from)) };
        points.AddRange(profile.Where(point => point.Coordinate > from && point.Coordinate < to)
            .Select(point => point with { Coordinate = point.Coordinate - from }));
        points.Add(new ElevationPoint(to - from, HeightAt(profile, to)));
        return points;
    }

    private static double HeightAt(IReadOnlyList<ElevationPoint> profile, double position)
    {
        var next = 1;
        while (next < profile.Count - 1 && profile[next].Coordinate < position)
            next++;
        var (a, b) = (profile[next - 1], profile[next]);
        return position == b.Coordinate
            ? b.Height
            : a.Height + (b.Height - a.Height) * (position - a.Coordinate) / (b.Coordinate - a.Coordinate);
    }

    private void AddEquipment(EquipmentDescription equipment)
    {
        var id = NewId(equipment.Name);
        var position = Regime.EquipmentPositions.GetValueOrDefault(equipment.Name, 1);
        ArcModel model = equipment switch
        {
            PumpDescription pump => CreatePump(id, pump, position),
            ValveDescription valve => new ValveModel(id, valve.Diameter, valve.OpenResistance) { Opening = position },
            CheckValveDescription valve => new CheckValveModel(id, valve.Diameter, valve.Resistance),
            ResistanceDescription resistance => new LocalResistanceModel(id, resistance.Diameter, resistance.Resistance),
            _ => throw new NotSupportedException($"Вид оборудования {equipment.GetType().Name} не поддерживается.")
        };
        Graph.AddArc(model, _nodeIds[equipment.From], _nodeIds[equipment.To]);
        _arcIds.Add(equipment.Name, [id]);
    }

    private static PumpModel CreatePump(long id, PumpDescription description, double frequency)
    {
        var pump = new PumpModel(id, description.Head, impellerReduction: description.ImpellerReduction);
        if (frequency == 0)
            pump.Stop(0);
        else
            pump.RelativeFrequency = frequency;
        return pump;
    }

    private long NewId(string name)
    {
        _names.Add(_nextId, name);
        return _nextId++;
    }

    private static IEnumerable<T> Sorted<T>(IEnumerable<T> items, Func<T, string> name) =>
        items.OrderBy(name, StringComparer.Ordinal);
}
