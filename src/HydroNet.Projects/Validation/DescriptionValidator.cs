using System.Globalization;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Fluids.Oil;
using HydroNet.Projects.Description;
using HydroNet.Projects.Units;

namespace HydroNet.Projects.Validation;

/// <summary>Проверяет описание трубопровода и режимы, собирая все замечания сразу.</summary>
public static class DescriptionValidator
{
    private const double ElevationJump = 1;
    private const double MaxSegments = 1e6;

    /// <summary>Проверяет описание и режимы. Исключений из-за содержимого описания не бросает.</summary>
    /// <param name="d">Описание трубопровода.</param>
    /// <param name="regimes">Режимы работы.</param>
    /// <returns>Замечания; пустой список, если описание верно.</returns>
    public static IReadOnlyList<ProjectIssue> Validate(PipelineDescription d, IReadOnlyList<OperatingRegime> regimes)
    {
        Guard.IsNotNull(d);
        Guard.IsNotNull(regimes);
        return [.. Validate(d, regimes, new ReadGaps()).Select(located => located.Issue)];
    }

    internal static List<(ProjectIssue Issue, IssueSource Source)> Validate(PipelineDescription description,
        IReadOnlyList<OperatingRegime> regimes, ReadGaps gaps)
    {
        var validation = new Validation(description, gaps);
        validation.CheckScheme();
        foreach (var regime in regimes)
            validation.CheckRegime(regime);
        return validation.Issues;
    }

    private sealed class Validation(PipelineDescription description, ReadGaps gaps)
    {
        private readonly HashSet<string> _nodes = [];
        private readonly Dictionary<string, PipeDescription> _pipes = [];
        private readonly Dictionary<string, EquipmentDescription> _equipment = [];
        private readonly Dictionary<string, OilDescription> _oils = [];
        private readonly HashSet<string> _soundOils = [];
        private readonly HashSet<string> _regimes = [];

        public List<(ProjectIssue Issue, IssueSource Source)> Issues { get; } = [];

        public void CheckScheme()
        {
            if (!IsPositive(description.AtmosphericPressure))
                Error("атмосферное давление должно быть конечным и больше нуля", null, new(SourceKind.Scheme));

            foreach (var node in description.Nodes)
                CheckName(node, _nodes.Add(node), new(SourceKind.Node, node), "узла");

            var arcs = new HashSet<string>();
            var connected = new HashSet<string>();
            var heights = new Dictionary<string, List<double>>();
            foreach (var pipe in description.Pipes)
            {
                CheckArc(pipe.Name, pipe.From, pipe.To, arcs, connected);
                _pipes.TryAdd(pipe.Name, pipe);
                if (!CheckPipe(pipe))
                    continue;
                AddHeight(heights, pipe.From, pipe.Profile[0].Height);
                AddHeight(heights, pipe.To, pipe.Profile[^1].Height);
            }

            foreach (var equipment in description.Equipment)
            {
                CheckArc(equipment.Name, equipment.From, equipment.To, arcs, connected);
                _equipment.TryAdd(equipment.Name, equipment);
                CheckEquipment(equipment);
            }

            foreach (var oil in description.Oils)
                CheckOil(oil);

            var tags = new HashSet<string>();
            foreach (var sensor in description.Sensors)
                CheckSensor(sensor, tags);

            foreach (var node in _nodes)
            {
                // A dropped pipe could have been the connection.
                if (!connected.Contains(node) && !gaps.Arcs && gaps.BrokenArcs.Count == 0)
                    Warn("к узлу ничего не подключено", node, new(SourceKind.Node, node));
                if (heights.TryGetValue(node, out var ends) && ends.Max() - ends.Min() > ElevationJump)
                    Warn($"отметки концов труб в узле расходятся на {Format(ends.Max() - ends.Min())} м", node,
                        new(SourceKind.Node, node));
            }
        }

        public void CheckRegime(OperatingRegime regime)
        {
            var source = new IssueSource(SourceKind.Regime, regime.Name, regime.Name);
            CheckName(regime.Name, _regimes.Add(regime.Name), source, "режима");

            foreach (var (node, boundary) in regime.Boundaries)
            {
                if (!_nodes.Contains(node) && !gaps.Nodes)
                    Error($"граница задана в неизвестном узле «{node}»", regime.Name,
                        new(SourceKind.Boundary, node, regime.Name));
                CheckBoundary(regime.Name, node, boundary);
            }

            if (!gaps.IncompleteRegimes.Contains(regime.Name))
            {
                if (regime.Boundaries.Values.All(boundary => boundary.Supply is null))
                    Error("в режиме нет ни одной подачи", regime.Name, source);
                if (regime.Boundaries.Values.All(boundary => boundary.Quantity != BoundaryQuantity.AbsolutePressure))
                    Error("в режиме нет ни одного узла с заданным давлением", regime.Name, source);
            }

            foreach (var (name, position) in regime.EquipmentPositions)
                CheckPosition(regime.Name, name, position);
        }

        private void CheckBoundary(string regime, string node, BoundaryCondition boundary)
        {
            var source = new IssueSource(SourceKind.Boundary, node, regime);
            var prefix = $"режим «{regime}»: ";
            if (!Enum.IsDefined(boundary.Quantity))
                Error($"{prefix}неизвестная граничная величина", node, source);
            else if (boundary.Quantity == BoundaryQuantity.AbsolutePressure && !IsPositive(boundary.Value))
                Error($"{prefix}абсолютное давление должно быть конечным и больше нуля", node, source);
            else if (boundary.Quantity != BoundaryQuantity.AbsolutePressure && !IsNonNegative(boundary.Value))
                Error($"{prefix}расход должен быть конечным и неотрицательным", node, source);

            if (boundary.Supply is not { } supply)
                return;
            if (!IsPositive(supply.Temperature))
                Error($"{prefix}температура подачи должна быть конечной и выше абсолютного нуля", node, source);
            else if (_oils.TryGetValue(supply.Oil, out var oil) && _soundOils.Contains(supply.Oil) &&
                     PropertiesError(oil, supply.Temperature) is { } reason)
                Error($"{prefix}свойства нефти «{supply.Oil}» при температуре подачи не определены: {reason}", node, source);
            else if (oil is not null && _soundOils.Contains(supply.Oil) && supply.Temperature <= oil.PourPoint)
                Warn($"{prefix}температура подачи не выше температуры застывания нефти «{supply.Oil}», " +
                     "расчёт трения для неё недостоверен", node, source);
            if (!_oils.ContainsKey(supply.Oil) && !gaps.HidesOil(supply.Oil))
                Error($"{prefix}неизвестная нефть «{supply.Oil}»", node, source);
        }

        private void CheckPosition(string regime, string name, double position)
        {
            var source = new IssueSource(SourceKind.Position, name, regime);
            var prefix = $"режим «{regime}»: ";
            switch (_equipment.GetValueOrDefault(name))
            {
                case PumpDescription when !IsNonNegative(position):
                    Error($"{prefix}частота должна быть конечной и неотрицательной", name, source);
                    break;
                case ValveDescription when position is not (>= 0 and <= 1):
                    Error($"{prefix}степень открытия должна лежать в пределах от 0 до 100 %", name, source);
                    break;
                case PumpDescription or ValveDescription:
                    break;
                case { }:
                    Error($"{prefix}положение задаётся только насосам и задвижкам", name, source);
                    break;
                case null when !gaps.HidesArc(name):
                    Error($"положение задано неизвестному оборудованию «{name}»", regime, source);
                    break;
            }
        }

        private void CheckArc(string name, string from, string to, HashSet<string> names, HashSet<string> connected)
        {
            var source = new IssueSource(SourceKind.Arc, name);
            CheckName(name, names.Add(name), source, "трубы или оборудования");
            connected.Add(from);
            connected.Add(to);
            foreach (var node in new[] { from, to }.Distinct())
                if (!_nodes.Contains(node) && !gaps.Nodes)
                    Error($"неизвестный узел «{node}»", name, source);
            if (from == to)
                Error($"начало и конец совпадают: «{from}»", name, source);
        }

        private bool CheckPipe(PipeDescription pipe)
        {
            var source = new IssueSource(SourceKind.Arc, pipe.Name);
            Require(IsPositive(pipe.InnerDiameter), "внутренний диаметр должен быть конечным и больше нуля", pipe.Name, source);
            Require(IsNonNegative(pipe.Roughness), "шероховатость должна быть конечной и неотрицательной", pipe.Name, source);
            Require(IsPositive(pipe.FrictionMultiplier), "множитель трения должен быть конечным и больше нуля", pipe.Name, source);
            Require(IsPositive(pipe.GridStep), "шаг сетки должен быть конечным и больше нуля", pipe.Name, source);
            if (pipe.Profile.Count < 2)
            {
                Error("в профиле должно быть не меньше двух точек", pipe.Name, source);
                return false;
            }

            if (pipe.Profile.Any(point => !double.IsFinite(point.Coordinate) || !double.IsFinite(point.Height)))
            {
                Error("координаты и отметки профиля должны быть конечными", pipe.Name, source);
                return false;
            }

            for (var i = 1; i < pipe.Profile.Count; i++)
                if (pipe.Profile[i].Coordinate <= pipe.Profile[i - 1].Coordinate)
                {
                    Error($"координаты профиля должны возрастать, а после {Kilometres(pipe.Profile[i - 1].Coordinate)} км " +
                          $"следует {Kilometres(pipe.Profile[i].Coordinate)} км", pipe.Name, source);
                    return false;
                }

            var length = pipe.Profile[^1].Coordinate - pipe.Profile[0].Coordinate;
            if (IsPositive(pipe.GridStep) && length / pipe.GridStep > MaxSegments)
                Error($"шаг сетки слишком мал: труба делится больше чем на {Format(MaxSegments)} частей", pipe.Name, source);
            return true;
        }

        private void CheckEquipment(EquipmentDescription equipment)
        {
            var source = new IssueSource(SourceKind.Arc, equipment.Name);
            switch (equipment)
            {
                case PumpDescription pump:
                    Require(pump.Head.All(double.IsFinite), "коэффициенты напора должны быть конечными", pump.Name, source);
                    if (pump.Head.All(double.IsFinite))
                        Require(pump.Head.Skip(1).Any(coefficient => coefficient != 0),
                            "напор должен зависеть от расхода: нужен ненулевой коэффициент после первого", pump.Name, source);
                    Require(pump.ImpellerReduction is >= 0 and < 1, "обточка должна быть не меньше 0 и меньше 100 %",
                        pump.Name, source);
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
                    Error($"вид оборудования {equipment.GetType().Name} не поддерживается", equipment.Name, source);
                    break;
            }

            void CheckResistance(double diameter, double resistance)
            {
                Require(IsPositive(diameter), "диаметр должен быть конечным и больше нуля", equipment.Name, source);
                Require(IsPositive(resistance), "сопротивление должно быть конечным и больше нуля", equipment.Name, source);
            }
        }

        private void CheckOil(OilDescription oil)
        {
            var source = new IssueSource(SourceKind.Oil, oil.Name);
            var before = Issues.Count;
            CheckName(oil.Name, _oils.TryAdd(oil.Name, oil), source, "нефти");
            Require(IsPositive(oil.Density), "плотность должна быть конечной и больше нуля", oil.Name, source);
            Require(IsPositive(oil.ReferencePressure), "опорное давление должно быть конечным и больше нуля", oil.Name, source);
            Require(oil.BulkModulus is null || IsPositive(oil.BulkModulus.Value),
                "модуль упругости должен быть конечным и больше нуля", oil.Name, source);
            Require(oil.HeatCapacity is null || IsPositive(oil.HeatCapacity.Value),
                "теплоёмкость должна быть конечной и больше нуля", oil.Name, source);
            Require(IsPositive(oil.PourPoint), "температура застывания должна быть конечной и выше абсолютного нуля",
                oil.Name, source);
            if (Issues.Count > before)
                return;
            if (PropertiesError(oil, StandardConditions.Temperature) is { } reason)
                Error($"недопустимые данные вязкости или плотности: {reason}", oil.Name, source);
            else
                _soundOils.Add(oil.Name);
        }

        private void CheckSensor(SensorDescription sensor, HashSet<string> tags)
        {
            var source = new IssueSource(SourceKind.Sensor, sensor.Tag);
            CheckName(sensor.Tag, tags.Add(sensor.Tag), source, "датчика");
            Require(IsPositive(sensor.Error), "погрешность должна быть конечной и больше нуля", sensor.Tag, source);
            if (!Enum.IsDefined(sensor.Quantity))
                Error("неизвестная измеряемая величина", sensor.Tag, source);
            else if (!UnitParser.TryGetFactor(sensor.Unit, sensor.Quantity.Dimension(), out _, out _))
                Error($"единица «{sensor.Unit}» не подходит для {UnitParser.Describe(sensor.Quantity.Dimension())}",
                    sensor.Tag, source);

            switch (sensor.Location)
            {
                case SensorLocation.AtNode { Node: var node } when !_nodes.Contains(node) && !gaps.Nodes:
                    Error($"неизвестный узел «{node}»", sensor.Tag, source);
                    break;
                case SensorLocation.OnPipe { Pipe: var name } when !_pipes.ContainsKey(name):
                    if (!gaps.HidesArc(name))
                        Error($"неизвестная труба «{name}»", sensor.Tag, source);
                    break;
                case SensorLocation.OnPipe { Pipe: var name, Position: var position }
                    when _pipes[name].Profile is { Count: > 0 } profile &&
                         !(position >= profile[0].Coordinate && position <= profile[^1].Coordinate):
                    Error($"километр {Kilometres(position)} вне трубы «{name}», допустимо " +
                          $"{Kilometres(profile[0].Coordinate)}–{Kilometres(profile[^1].Coordinate)}", sensor.Tag, source);
                    break;
            }
        }

        private void CheckName(string name, bool isNew, IssueSource source, string kind)
        {
            if (string.IsNullOrWhiteSpace(name))
                Error($"имя {kind} не задано", name, source);
            else if (!isNew)
                Error($"имя {kind} повторяется", name, source);
        }

        private void Require(bool condition, string message, string name, IssueSource source)
        {
            if (!condition)
                Error(message, name, source);
        }

        private void Error(string message, string? name, IssueSource source) =>
            Issues.Add((new ProjectIssue(IssueSeverity.Error, message, name), source));

        private void Warn(string message, string name, IssueSource source) =>
            Issues.Add((new ProjectIssue(IssueSeverity.Warning, message, name), source));

        private static void AddHeight(Dictionary<string, List<double>> heights, string node, double height)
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
                var passport = oil.ToPassport(1);
                new OilPropertiesModel([passport]).EvaluateProperties(new OilMixture([(passport, 1)]),
                    StandardConditions.Pressure, temperature);
                return null;
            }
            catch (ArgumentException error)
            {
                return GuardMessage.Clean(error.Message);
            }
        }

        private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

        private static bool IsNonNegative(double value) => double.IsFinite(value) && value >= 0;

        private static string Kilometres(double metres) => Format(metres / 1000);

        private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
