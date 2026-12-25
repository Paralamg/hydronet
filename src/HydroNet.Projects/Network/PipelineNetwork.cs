using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Network;

/// <summary>Расчётный граф одного режима.</summary>
/// <remarks>
/// Номера узлов и дуг графа совпадают с номерами описания. Порядок определяется номерами и не зависит от порядка
/// объектов в описании. Каждый вызов <see cref="Build"/> создаёт новые модели.
/// </remarks>
public sealed partial class PipelineNetwork
{
    private const double SecondsPerHour = 3600;

    private readonly Dictionary<long, OilMixture> _oils = [];
    private readonly Dictionary<long, string?> _nodeNames, _arcNames;

    private PipelineNetwork(PipelineDescription description, OperatingRegime regime)
    {
        Regime = regime;
        var passports = description.Oils.OrderBy(oil => oil.Id).Select(oil => oil.ToPassport()).ToArray();
        Properties = new OilPropertiesModel(passports);
        foreach (var passport in passports)
            _oils.Add(passport.Id, new OilMixture([(passport, 1)]));
        _nodeNames = description.Nodes.ToDictionary(node => node.Id, node => node.Name);
        _arcNames = description.Pipes.Select(pipe => (pipe.Id, pipe.Name))
            .Concat(description.Equipment.Select(equipment => (equipment.Id, equipment.Name)))
            .ToDictionary(arc => arc.Id, arc => arc.Name);

        // Offtakes have no oil of their own. The first supply only gives the initial density.
        var defaultOil = regime.Boundaries.OrderBy(pair => pair.Key).Select(pair => pair.Value.Supply)
            .First(supply => supply is not null)!.Oil;
        foreach (var node in description.Nodes.OrderBy(node => node.Id))
            Graph.AddNode(regime.Boundaries.TryGetValue(node.Id, out var boundary)
                ? Create(Label.Node(node.Id, node.Name), "давление или расход на границе",
                    () => CreateBoundary(node.Id, boundary, defaultOil))
                : new JunctionModel(node.Id));

        var profiles = description.Profiles.ToDictionary(profile => profile.Id, profile => profile.Points);
        var arcs = description.Pipes.Select(pipe => (pipe.From, pipe.To, Model: Create(Label.Arc(pipe.Id, pipe.Name),
                "размеры или профиль", () => CreatePipe(pipe, profiles[pipe.Profile]))))
            .Concat(description.Equipment.Select(equipment => (equipment.From, equipment.To, Model: Create(
                Label.Arc(equipment.Id, equipment.Name), "размеры, характеристика или положение", () => CreateEquipment(equipment)))));
        foreach (var (from, to, model) in arcs.OrderBy(arc => arc.Model.Id))
            Graph.AddArc(model, from, to);
    }

    /// <summary>Строит граф режима.</summary>
    /// <param name="project">Проверенное описание.</param>
    /// <param name="regime">Имя режима.</param>
    /// <remarks>
    /// Объёмный расход границы переводится в массовый по плотности при стандартных условиях: рабочую плотность уточняет
    /// стационарный расчёт. Затраты пропорциональны размеру сети и сетки труб.
    /// </remarks>
    /// <exception cref="ArgumentException">Режима нет; в сообщении перечислены имеющиеся.</exception>
    /// <exception cref="SteadyCalculationException">Величина описания слишком велика или мала для расчёта.</exception>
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

    internal OperatingRegime Regime { get; }

    internal IFluidMixture Oil(long id) => _oils[id];

    internal double StandardDensity(IFluidMixture mixture) =>
        Properties.EvaluateDensity(mixture, StandardConditions.Pressure, StandardConditions.Temperature).Value;

    /// <summary>Adds names to ids in a solver message. Other numbers, such as an iteration limit, stay as they are.</summary>
    internal string AddNames(string message) => Reference().Replace(message, reference =>
    {
        var names = reference.Groups["node"].Success ? _nodeNames : _arcNames;
        return reference.Groups["kind"].Value + Integer().Replace(reference.Groups["ids"].Value, number =>
            long.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? Label.Numbered(id, names.GetValueOrDefault(id))
                : number.Value);
    });

    /// <summary>The validator only warns about implausible values, but the models may refuse extreme ones.</summary>
    private T Create<T>(string label, string values, Func<T> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException error)
        {
            throw new SteadyCalculationException($"Режим «{Label.OneLine(Regime.Name)}» не рассчитан. " +
                $"{label}: {values} вне пределов, допустимых для расчёта.", error);
        }
    }

    private NodeModel CreateBoundary(long id, BoundaryCondition boundary, long defaultOil)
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

    private static ArcModel CreatePipe(PipeDescription pipe, IReadOnlyList<ElevationPoint> route)
    {
        var part = pipe.Cut(route);
        var start = part[0].Coordinate;
        ElevationPoint[] profile = [.. part.Select(point => point with { Coordinate = point.Coordinate - start })];
        return new PipeModel(pipe.Id,
            new PipeGeometry(profile[^1].Coordinate, pipe.InnerDiameter, pipe.Roughness, pipe.GridStep, profile),
            resistanceMultiplier: pipe.FrictionMultiplier);
    }

    private ArcModel CreateEquipment(EquipmentDescription equipment)
    {
        var (id, position) = (equipment.Id, Regime.EquipmentPositions.GetValueOrDefault(equipment.Id, 1));
        return equipment switch
        {
            PumpDescription pump => CreatePump(pump, position),
            ValveDescription valve => new ValveModel(id, valve.Diameter, valve.OpenResistance) { Opening = position },
            CheckValveDescription valve => new CheckValveModel(id, valve.Diameter, valve.Resistance),
            ResistanceDescription resistance => new LocalResistanceModel(id, resistance.Diameter, resistance.Resistance),
            _ => throw new NotSupportedException($"Вид оборудования {equipment.GetType().Name} не поддерживается.")
        };
    }

    private static PumpModel CreatePump(PumpDescription description, double frequency)
    {
        // The core takes the argument of the head polynomial in m3/h.
        var head = description.Head.Select((coefficient, power) => coefficient / Math.Pow(SecondsPerHour, power));
        var pump = new PumpModel(description.Id, [.. head], impellerReduction: description.ImpellerReduction);
        if (frequency == 0)
            pump.Stop(0);
        else
            pump.RelativeFrequency = frequency;
        return pump;
    }

    [GeneratedRegex(@"(?<kind>(?:(?<node>\b(?:узел|узл\p{L}*|поставщик\p{L}*))|\b(?:дуг|клапан|насос|задвижк|труб)\p{L}*):? )(?<ids>\d+(?:, \d+)*)",
        RegexOptions.IgnoreCase)]
    private static partial Regex Reference();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Integer();
}
