using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;

namespace HydroNet.Scaling.Networks;

/// <summary>Сорт нефти стенда.</summary>
/// <param name="Id">Идентификатор паспорта партии.</param>
/// <param name="Density">Плотность при 101 325 Па, кг/м³.</param>
/// <param name="Viscosity">Кинематическая вязкость, м²/с.</param>
public sealed record Oil(long Id, double Density, double Viscosity);

/// <summary>Последовательно собирает сеть стенда; идентификаторы узлов и дуг растут с 1.</summary>
/// <remarks>
/// Высоты задаются только профилем труб: модели узлов отметку не хранят. Расход положителен от начала к концу дуги.
/// Один построитель собирает одну сеть.
/// </remarks>
public sealed class NetworkBuilder
{
    private const double Temperature = 285.15;
    private const double ReferencePressure = 101325;
    private const double BulkModulus = 1.5e9;
    private const double PourPoint = 255;
    private const double HeatTransfer = 100;
    internal const double Roughness = 0.15e-3;
    // HM-7000: head in metres H = PumpShutoffHead * w^2 - PumpResistance * Q^2, Q in m3/h.
    internal const double PumpShutoffHead = 260;
    internal const double PumpResistance = 1.1e-6;
    private const double YoungModulus = 2.06e11;
    private const double PoissonRatio = 0.3;
    private static readonly double[] Hm7000 = [PumpShutoffHead, 0, -PumpResistance];

    private readonly double _maxSegmentLength;
    private readonly double _initialMassFlow;
    private readonly OilPropertiesModel _properties;
    private readonly OilMixture _defaultOil;
    private readonly Graph _graph = new();
    private readonly List<PumpModel> _scenarioPumps = [];
    private readonly Dictionary<long, (PipeModel Pipe, double HeadDistanceKm)> _pipes = [];
    private readonly Dictionary<long, PumpModel> _pumps = [];
    private readonly List<long> _pumpIds = [];
    private int _stations;
    private int _closedValves;
    private double _pipeLength;

    /// <summary>Создаёт пустой построитель.</summary>
    /// <param name="maxSegmentLength">Наибольший шаг сетки труб, м.</param>
    /// <param name="oils">Сорта нефти; первый — сорт по умолчанию.</param>
    /// <param name="initialMassFlow">Начальный расход открытых дуг, кг/с. Сети с кольцами нужен порядок рабочего расхода.</param>
    public NetworkBuilder(double maxSegmentLength, IReadOnlyList<Oil> oils, double initialMassFlow = 1)
    {
        Guard.IsTrue(double.IsFinite(maxSegmentLength) && maxSegmentLength > 0, nameof(maxSegmentLength));
        Guard.IsNotNull(oils);
        Guard.IsNotEmpty(oils, nameof(oils));
        Guard.IsTrue(double.IsFinite(initialMassFlow) && initialMassFlow > 0, nameof(initialMassFlow));
        _maxSegmentLength = maxSegmentLength;
        _initialMassFlow = initialMassFlow;
        var passports = oils.Select(oil => new OilPassport(oil.Id, oil.Id, oil.Density, ReferencePressure,
            BulkModulus, new ViscosityData.Constant(oil.Viscosity), null, PourPoint, HeatTransfer)).ToArray();
        _properties = new OilPropertiesModel(passports);
        _defaultOil = new OilMixture([(passports[0], 1)]);
    }

    /// <summary>Добавляет внутренний узел.</summary>
    /// <param name="height">Отметка узла, м.</param>
    /// <param name="pressureGuess">Начальное абсолютное давление, Па.</param>
    /// <returns>Идентификатор узла.</returns>
    public long Junction(double height, double pressureGuess) =>
        AddNode(new JunctionModel(NextNodeId, pressureGuess));

    /// <summary>Добавляет поставщика сорта по умолчанию с заданным давлением.</summary>
    /// <param name="height">Отметка узла, м.</param>
    /// <param name="pressure">Абсолютное давление, Па.</param>
    /// <returns>Идентификатор узла.</returns>
    public long Supply(double height, double pressure) =>
        AddNode(ProducerModel.FromPressure(NextNodeId, pressure, _defaultOil, Temperature));

    /// <summary>Добавляет пункт сдачи с заданным отбором.</summary>
    /// <param name="height">Отметка узла, м.</param>
    /// <param name="massFlow">Отбор, кг/с.</param>
    /// <returns>Идентификатор узла.</returns>
    public long Delivery(double height, double massFlow) =>
        AddNode(ConsumerModel.FromMassFlowRate(NextNodeId, massFlow));

    /// <summary>Добавляет волновую трубу.</summary>
    /// <param name="from">Начальный узел.</param>
    /// <param name="to">Конечный узел.</param>
    /// <param name="length">Длина, м.</param>
    /// <param name="diameter">Внутренний диаметр, м.</param>
    /// <param name="wall">Толщина стенки, м.</param>
    /// <param name="startHeight">Отметка начала, м.</param>
    /// <param name="endHeight">Отметка конца, м.</param>
    /// <param name="headDistance">Расстояние от головы сети, км; нужно для заполнения партиями.</param>
    /// <returns>Идентификатор дуги.</returns>
    public long Pipe(long from, long to, double length, double diameter, double wall,
        double startHeight, double endHeight, double headDistance)
    {
        var geometry = new PipeGeometry(length, diameter, Roughness, _maxSegmentLength,
            [new ElevationPoint(0, startHeight), new ElevationPoint(length, endHeight)]);
        var pipe = new PipeModel(NextArcId, geometry, PipeMode.Wave,
            new PipeWall(wall, YoungModulus, PoissonRatio));
        var id = AddArc(pipe, from, to);
        _pipes.Add(id, (pipe, headDistance));
        _pipeLength += length;
        return id;
    }

    /// <summary>Добавляет задвижку или местное сопротивление.</summary>
    /// <param name="from">Начальный узел.</param>
    /// <param name="to">Конечный узел.</param>
    /// <param name="diameter">Диаметр прохода, м.</param>
    /// <param name="xi">Коэффициент местного сопротивления.</param>
    /// <param name="closed">Задвижка закрыта.</param>
    /// <returns>Идентификатор дуги.</returns>
    public long Valve(long from, long to, double diameter, double xi, bool closed = false)
    {
        var id = AddArc(new ValveModel(NextArcId, diameter, xi) { Opening = closed ? 0 : 1 }, from, to);
        if (closed)
            _closedValves++;
        return id;
    }

    /// <summary>Добавляет насос HM-7000.</summary>
    /// <param name="from">Всасывающий узел.</param>
    /// <param name="to">Напорный узел.</param>
    /// <param name="relativeFrequency">Относительная частота вращения.</param>
    /// <returns>Идентификатор дуги.</returns>
    public long Pump(long from, long to, double relativeFrequency = 1.0)
    {
        var pump = new PumpModel(NextArcId, Hm7000, relativeFrequency);
        var id = AddArc(pump, from, to);
        _pumps.Add(id, pump);
        _pumpIds.Add(id);
        return id;
    }

    /// <summary>Идентификаторы дуг насосов в порядке добавления.</summary>
    public IReadOnlyList<long> PumpIds => _pumpIds;

    /// <summary>Учитывает ещё одну НПС.</summary>
    public void MarkStation() => _stations++;

    /// <summary>Отмечает насос как кандидата для возмущения в сценарии.</summary>
    /// <param name="pumpArcId">Идентификатор дуги насоса.</param>
    public void MarkScenarioPump(long pumpArcId) => _scenarioPumps.Add(_pumps[pumpArcId]);

    /// <summary>Заполняет начальное состояние сортом поставщиков и возвращает сеть.</summary>
    /// <returns>Построенная сеть.</returns>
    /// <remarks>Затраты O(N + M) для N узлов и M дуг.</remarks>
    public BuiltNetwork Build()
    {
        new GraphInitializer(_properties).Initialize(_graph);
        SeedFlows();
        var stats = new NetworkStats(_graph.Nodes.Count, _graph.Arcs.Count, _pipes.Count, _stations, _pumps.Count,
            _closedValves, CountRings(), _pipeLength / 1000);
        return new BuiltNetwork(_graph, _properties, stats, _scenarioPumps, _pipes);
    }

    // A cold start with zero flows degenerates on level arcs between equal pressures, so every open arc starts with
    // a small flow from its start to its end. The solver sets dead ends back to zero.
    private void SeedFlows()
    {
        foreach (var arc in _graph.Arcs)
        {
            var model = arc.Model!;
            if (model is IClosableArc { IsClosed: true })
                continue;

            model.InletFlow = model.InletFlow with { MassFlowRate = _initialMassFlow };
            model.OutletFlow = model.OutletFlow with { MassFlowRate = _initialMassFlow };
        }
    }

    private long NextNodeId => _graph.Nodes.Count + 1;

    private long NextArcId => _graph.Arcs.Count + 1;

    private long AddNode(INodeModel model) => _graph.AddNode(model).Id;

    private long AddArc(IArcModel model, long from, long to) => _graph.AddArc(model, from, to).Id;

    // Cyclomatic number of the open subgraph: every open arc that joins already connected nodes closes a ring.
    private int CountRings()
    {
        var parents = new long[_graph.Nodes.Count + 1];
        for (var id = 0; id < parents.Length; id++)
            parents[id] = id;

        long Root(long id)
        {
            while (parents[id] != id)
                id = parents[id] = parents[parents[id]];
            return id;
        }

        var rings = 0;
        foreach (var arc in _graph.Arcs)
        {
            if (arc.Model is IClosableArc { IsClosed: true })
                continue;

            var (start, end) = (Root(arc.Start.Id), Root(arc.End.Id));
            if (start == end)
                rings++;
            else
                parents[start] = end;
        }

        return rings;
    }
}
