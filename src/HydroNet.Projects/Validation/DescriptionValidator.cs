using System.Globalization;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Projects.Description;
using HydroNet.Projects.Files;

namespace HydroNet.Projects.Validation;

/// <summary>Проверяет описание трубопровода и режимы, собирая все замечания сразу.</summary>
public static class DescriptionValidator
{
    private const double ElevationJump = 1;
    private const double MaxSegments = 1e6;

    /// <summary>Проверяет описание и режимы. Исключений из-за содержимого описания не бросает.</summary>
    /// <param name="d">Описание трубопровода.</param>
    /// <param name="regimes">Режимы работы.</param>
    /// <returns>
    /// Замечания; пустой список, если описание верно. Правдоподобие величин проверяется предупреждениями: так видны
    /// значения не в СИ, например диаметр в миллиметрах.
    /// </returns>
    public static IReadOnlyList<ProjectIssue> Validate(PipelineDescription d, IReadOnlyList<OperatingRegime> regimes)
    {
        Guard.IsNotNull(d);
        Guard.IsNotNull(regimes);
        return [.. ValidateFiles(d, regimes).Select(issue => issue with { File = null })];
    }

    /// <summary>The same issues with the project files that hold the objects.</summary>
    internal static List<ProjectIssue> ValidateFiles(PipelineDescription description, IReadOnlyList<OperatingRegime> regimes)
    {
        var validation = new Validation(description);
        validation.CheckDescription();
        foreach (var regime in regimes)
            validation.CheckRegime(regime);
        return validation.Issues;
    }

    private sealed class Validation(PipelineDescription description)
    {
        private readonly Dictionary<long, NodeDescription> _nodes = [];
        private readonly Dictionary<long, PipeDescription> _pipes = [];
        private readonly Dictionary<long, EquipmentDescription> _equipment = [];
        private readonly Dictionary<long, ProfileDescription> _profiles = [];
        private readonly HashSet<long> _soundProfiles = [];
        private readonly Dictionary<long, OilDescription> _oils = [];
        private readonly HashSet<long> _soundOils = [];
        private readonly HashSet<string> _regimes = [];

        // Place of the object being checked.
        private string _file = "", _object = "";

        public List<ProjectIssue> Issues { get; } = [];

        public void CheckDescription()
        {
            At(ProjectFiles.Models, "");
            Positive(description.AtmosphericPressure, "атмосферное давление");
            foreach (var node in description.Nodes)
            {
                At(ProjectFiles.Topology, Label.Node(node.Id, node.Name));
                CheckId(node.Id, _nodes.TryAdd(node.Id, node));
                Require(Enum.IsDefined(node.Type), "неизвестный вид узла");
            }

            foreach (var profile in description.Profiles)
                CheckProfile(profile);

            var arcs = new HashSet<long>();
            var connected = new HashSet<long>();
            var heights = new Dictionary<long, List<double>>();
            foreach (var pipe in description.Pipes)
            {
                CheckArc(pipe.Id, pipe.From, pipe.To, pipe.Name, arcs, connected);
                _pipes.TryAdd(pipe.Id, pipe);
                if (!CheckPipe(pipe))
                    continue;
                var part = pipe.Cut(_profiles[pipe.Profile].Points);
                AddHeight(heights, pipe.From, part[0].Height);
                AddHeight(heights, pipe.To, part[^1].Height);
            }

            foreach (var equipment in description.Equipment)
            {
                CheckArc(equipment.Id, equipment.From, equipment.To, equipment.Name, arcs, connected);
                _equipment.TryAdd(equipment.Id, equipment);
                CheckEquipment(equipment);
            }

            foreach (var node in _nodes.Values)
            {
                At(ProjectFiles.Topology, Label.Node(node.Id, node.Name));
                if (!connected.Contains(node.Id))
                    Warn("к узлу ничего не подключено");
                if (heights.TryGetValue(node.Id, out var ends) && ends.Max() - ends.Min() > ElevationJump)
                    Warn($"отметки концов труб в узле расходятся на {Format(ends.Max() - ends.Min())} м");
            }

            foreach (var oil in description.Oils)
                CheckOil(oil);

            var points = new HashSet<long>();
            foreach (var point in description.DataPoints)
                CheckDataPoint(point, points);
        }

        public void CheckRegime(OperatingRegime regime)
        {
            var file = ProjectFiles.Regime(regime.Name);
            At(file, Label.Regime(regime.Name));
            Require(!string.IsNullOrWhiteSpace(regime.Name), "имя режима не задано");
            Require(_regimes.Add(regime.Name), "имя режима повторяется");
            Require(description.Nodes.Any(node => node.Type == NodeType.Supply), "в сети нет ни одной подачи");
            Require(regime.Boundaries.Values.Any(boundary => boundary.Quantity == BoundaryQuantity.AbsolutePressure),
                "нет ни одного узла с заданным давлением");

            foreach (var node in _nodes.Values.Where(node => node.Type != NodeType.Junction && !regime.Boundaries.ContainsKey(node.Id)))
            {
                At(file, Label.Node(node.Id, node.Name));
                Error($"режим «{regime.Name}» не задаёт давление или расход {(node.Type == NodeType.Supply ? "подачи" : "отбора")}");
            }

            foreach (var (id, boundary) in regime.Boundaries)
            {
                var node = _nodes.GetValueOrDefault(id);
                At(file, Label.Node(id, node?.Name));
                CheckBoundary(node, boundary);
            }

            foreach (var (id, position) in regime.EquipmentPositions)
            {
                var equipment = _equipment.GetValueOrDefault(id);
                At(file, Label.Arc(id, equipment?.Name ?? _pipes.GetValueOrDefault(id)?.Name));
                CheckPosition(id, equipment, position);
            }
        }

        private void CheckBoundary(NodeDescription? node, BoundaryCondition boundary)
        {
            if (node is null)
            {
                Error("режим задаёт границу в неизвестном узле");
                return;
            }

            if (node.Type == NodeType.Junction)
            {
                Error("режим задаёт границу во внутреннем узле; его вид должен быть supply или offtake, а не junction");
                return;
            }

            if (!Enum.IsDefined(boundary.Quantity))
                Error("неизвестная граничная величина");
            else if (boundary.Quantity == BoundaryQuantity.AbsolutePressure)
            {
                if (Positive(boundary.Value, "абсолютное давление"))
                    Expect(boundary.Value, 1e4, 3e7, "давление", "Па");
            }
            else if (NonNegative(boundary.Value, "расход"))
            {
                if (boundary.Quantity == BoundaryQuantity.MassFlowRate)
                    Expect(boundary.Value, 0, 2e4, "расход", "кг/с");
                else
                    Expect(boundary.Value, 0, 20, "расход", "м³/с");
            }

            if (node.Type == NodeType.Offtake)
                Require(boundary.Supply is null, "у отбора не задаётся нефть и её температура");
            else if (boundary.Supply is { } supply)
                CheckSupply(supply);
            else
                Error("у подачи не задана нефть и её температура");
        }

        private void CheckSupply(SupplyDescription supply)
        {
            var isTemperatureSound = Positive(supply.Temperature, "температура подачи");
            if (!_oils.TryGetValue(supply.Oil, out var oil))
            {
                Error($"неизвестна {Label.Oil(supply.Oil)}");
                return;
            }

            if (!isTemperatureSound || !_soundOils.Contains(oil.Id))
                return;
            var label = Label.Oil(oil.Id, oil.Name);
            if (PropertiesError(oil, supply.Temperature) is { } reason)
                Error($"свойства при температуре подачи не определены, {label}: {reason}");
            else if (supply.Temperature <= oil.PourPoint)
                Warn($"температура подачи не выше температуры застывания, {label}: расчёт трения недостоверен");
            else
                Expect(supply.Temperature, 200, 500, "температура подачи", "К");
        }

        private void CheckPosition(long id, EquipmentDescription? equipment, double position)
        {
            switch (equipment)
            {
                case PumpDescription:
                    if (NonNegative(position, "частота"))
                        Expect(position, 0, 2, "частота", "номинальной");
                    break;
                case ValveDescription:
                    Require(position is >= 0 and <= 1, "степень открытия должна лежать в пределах от 0 до 1");
                    break;
                case null when !_pipes.ContainsKey(id):
                    Error("режим задаёт положение неизвестной дуги");
                    break;
                default:
                    Error("положение задаётся только насосам и задвижкам");
                    break;
            }
        }

        private void CheckArc(long id, long from, long to, string? name, HashSet<long> ids, HashSet<long> connected)
        {
            At(ProjectFiles.Topology, Label.Arc(id, name));
            CheckId(id, ids.Add(id));
            connected.Add(from);
            connected.Add(to);
            foreach (var node in new[] { from, to }.Distinct().Where(node => !_nodes.ContainsKey(node)))
                Error($"неизвестен {Label.Node(node)}");
            Require(from != to, $"начало и конец совпадают: {Label.Node(from)}");
            At(ProjectFiles.Models, Label.Arc(id, name));
        }

        private void CheckProfile(ProfileDescription profile)
        {
            At(ProjectFiles.Profiles, Label.Profile(profile.Id, profile.Name));
            CheckId(profile.Id, _profiles.TryAdd(profile.Id, profile));
            var points = profile.Points;
            if (points.Count < 2)
                Error("в профиле должно быть не меньше двух точек");
            else if (points.Any(point => !double.IsFinite(point.Coordinate) || !double.IsFinite(point.Height)))
                Error("координаты и отметки профиля должны быть конечными");
            else if (Enumerable.Range(1, points.Count - 1).FirstOrDefault(i => points[i].Coordinate <= points[i - 1].Coordinate) is > 0 and var i)
                Error($"координаты профиля должны возрастать, а после {Format(points[i - 1].Coordinate)} м следует " +
                      $"{Format(points[i].Coordinate)} м");
            else
                _soundProfiles.Add(profile.Id);
        }

        /// <returns>Whether the part of the profile taken by the pipe is known.</returns>
        private bool CheckPipe(PipeDescription pipe)
        {
            if (Positive(pipe.InnerDiameter, "внутренний диаметр"))
                Expect(pipe.InnerDiameter, 0.01, 3, "внутренний диаметр", "м");
            if (NonNegative(pipe.Roughness, "шероховатость"))
                Expect(pipe.Roughness, 0, 0.01, "шероховатость", "м");
            Positive(pipe.FrictionMultiplier, "множитель трения");
            var isStepSound = Positive(pipe.GridStep, "шаг сетки");
            if (!_profiles.TryGetValue(pipe.Profile, out var profile))
            {
                Error($"неизвестен {Label.Profile(pipe.Profile)}");
                return false;
            }

            if (!_soundProfiles.Contains(profile.Id))
                return false;
            var (first, last) = (profile.Points[0].Coordinate, profile.Points[^1].Coordinate);
            var (start, end) = (pipe.Start ?? first, pipe.End ?? last);
            if (!(start >= first && end <= last && start < end))
            {
                Error($"отрезок профиля {Format(start)}–{Format(end)} м недопустим: начало должно быть меньше конца, " +
                      $"{Label.Profile(profile.Id, profile.Name)} занимает {Format(first)}–{Format(last)} м");
                return false;
            }

            Require(!isStepSound || (end - start) / pipe.GridStep <= MaxSegments,
                $"шаг сетки слишком мал: труба делится больше чем на {Format(MaxSegments)} частей");
            return true;
        }

        private void CheckEquipment(EquipmentDescription equipment)
        {
            switch (equipment)
            {
                case PumpDescription pump:
                    if (!pump.Head.All(double.IsFinite))
                        Error("коэффициенты напора должны быть конечными");
                    else
                        Require(pump.Head.Skip(1).Any(coefficient => coefficient != 0),
                            "напор должен зависеть от расхода: нужен ненулевой коэффициент после первого");
                    Require(pump.ImpellerReduction is >= 0 and < 1, "обточка должна быть не меньше 0 и меньше 1");
                    break;
                case ValveDescription valve:
                    CheckResistance(valve.Diameter, valve.OpenResistance);
                    break;
                case CheckValveDescription valve:
                    CheckResistance(valve.Diameter, valve.Resistance);
                    break;
                case ResistanceDescription resistance:
                    CheckResistance(resistance.Diameter, resistance.Resistance);
                    break;
                default:
                    Error($"вид оборудования {equipment.GetType().Name} не поддерживается");
                    break;
            }

            void CheckResistance(double diameter, double resistance)
            {
                if (Positive(diameter, "диаметр"))
                    Expect(diameter, 0.01, 3, "диаметр", "м");
                Positive(resistance, "сопротивление");
            }
        }

        private void CheckOil(OilDescription oil)
        {
            At(ProjectFiles.Fluids, Label.Oil(oil.Id, oil.Name));
            CheckId(oil.Id, _oils.TryAdd(oil.Id, oil));
            var isSound = Positive(oil.Density, "плотность") & Positive(oil.ReferencePressure, "опорное давление") &
                          Positive(oil.BulkModulus ?? 1, "модуль упругости") & Positive(oil.HeatCapacity ?? 1, "теплоёмкость") &
                          Positive(oil.PourPoint, "температура застывания");
            if (!isSound)
                return;
            if (PropertiesError(oil, StandardConditions.Temperature) is { } reason)
            {
                Error($"недопустимые данные вязкости или плотности: {reason}");
                return;
            }

            _soundOils.Add(oil.Id);
            Expect(oil.Density, 500, 1200, "плотность", "кг/м³");
            Expect(oil.PourPoint, 150, 400, "температура застывания", "К");
            Expect(oil.Viscosity switch
            {
                ViscosityData.Constant constant => constant.Nu,
                ViscosityData.Exponential exponential => exponential.Nu0,
                ViscosityData.Table table => table.Nu20,
                _ => throw new NotSupportedException($"Данные вязкости {oil.Viscosity.GetType().Name} не поддерживаются.")
            }, 1e-7, 0.01, "вязкость", "м²/с");
        }

        private void CheckDataPoint(DataPointDescription point, HashSet<long> ids)
        {
            At(ProjectFiles.DataPoints, Label.DataPoint(point.Id, point.Name));
            CheckId(point.Id, ids.Add(point.Id));
            Positive(point.Error, "погрешность");
            if (!Enum.IsDefined(point.Quantity))
                Error("неизвестная величина");
            else if (point.Quantity.IsFlow() != point.Location is DataPointLocation.OnArc)
                Error(point.Quantity.IsFlow()
                    ? "расход привязывается к дуге: в узле с несколькими дугами он неоднозначен"
                    : "давление, температура и свойства нефти привязываются к узлу");
            else if (point.Location is DataPointLocation.AtNode { Node: var node } && !_nodes.ContainsKey(node))
                Error($"неизвестен {Label.Node(node)}");
            else if (point.Location is DataPointLocation.OnArc { Arc: var arc } && !_pipes.ContainsKey(arc) && !_equipment.ContainsKey(arc))
                Error($"неизвестна {Label.Arc(arc)}");
        }

        private void At(string file, string name) => (_file, _object) = (file, name);

        private void CheckId(long id, bool isNew)
        {
            Require(id > 0, "id должен быть больше нуля");
            Require(isNew, "id повторяется");
        }

        private bool Positive(double value, string quantity) =>
            Require(double.IsFinite(value) && value > 0, $"{quantity}: требуется конечное значение больше нуля");

        private bool NonNegative(double value, string quantity) =>
            Require(double.IsFinite(value) && value >= 0, $"{quantity}: требуется конечное неотрицательное значение");

        /// <summary>Files have no units, so a value far from practice most likely is not in SI.</summary>
        private void Expect(double value, double min, double max, string quantity, string unit)
        {
            if (value < min || value > max)
                Warn($"{quantity} {value.ToString("G6", CultureInfo.InvariantCulture)} {unit} выглядит неправдоподобно, " +
                     "проверьте, что значение в СИ");
        }

        private bool Require(bool condition, string message)
        {
            if (!condition)
                Error(message);
            return condition;
        }

        private void Error(string message) => Add(IssueSeverity.Error, message);

        private void Warn(string message) => Add(IssueSeverity.Warning, message);

        private void Add(IssueSeverity severity, string message) =>
            Issues.Add(new ProjectIssue(severity, message, _object.Length == 0 ? null : _object, _file));

        private static void AddHeight(Dictionary<long, List<double>> heights, long node, double height)
        {
            if (!heights.TryGetValue(node, out var values))
                heights[node] = values = [];
            values.Add(height);
        }

        // The property models own the rules for viscosity data, so ask them instead of repeating the rules.
        private static string? PropertiesError(OilDescription oil, double temperature)
        {
            try
            {
                var passport = oil.ToPassport();
                new OilPropertiesModel([passport]).EvaluateProperties(new OilMixture([(passport, 1)]),
                    StandardConditions.Pressure, temperature);
                return null;
            }
            catch (ArgumentException error)
            {
                return GuardMessage.Clean(error.Message);
            }
        }

        private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
