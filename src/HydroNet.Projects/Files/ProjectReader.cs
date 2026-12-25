using HydroNet.Fluids.Oil;
using HydroNet.Fluids.Oil.Viscosity;
using HydroNet.Projects.Description;
using HydroNet.Projects.Units;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Files;

/// <summary>Reads a project folder and adds files and lines to the issues of the validator.</summary>
internal sealed class ProjectReader
{
    private const string Scheme = "схема.yaml", Oils = "нефти.yaml", Sensors = "датчики.yaml", Additives = "присадки.yaml";
    private const string Regimes = "режимы", Profiles = "профиль", Extension = ".yaml";
    private const string GaugePressure = "давление избыточное", AbsolutePressure = "давление абсолютное";

    private static readonly Dictionary<string, SensorQuantity> Quantities = new()
    {
        [GaugePressure] = SensorQuantity.GaugePressure,
        [AbsolutePressure] = SensorQuantity.AbsolutePressure,
        ["массовый расход"] = SensorQuantity.MassFlowRate,
        ["объёмный расход рабочий"] = SensorQuantity.WorkingVolumeFlowRate,
        ["объёмный расход приведённый"] = SensorQuantity.StandardVolumeFlowRate,
        ["температура"] = SensorQuantity.Temperature,
        ["плотность"] = SensorQuantity.Density,
        ["вязкость"] = SensorQuantity.KinematicViscosity
    };

    private readonly List<ProjectIssue> _issues = [];
    private readonly Dictionary<IssueSource, (string File, int Line)> _places = [];
    private readonly ReadGaps _gaps = new();
    private readonly ProjectFiles _files;

    private readonly List<string> _nodes = [];
    private readonly List<PipeDescription> _pipes = [];
    private readonly List<EquipmentDescription> _equipment = [];
    private double _atmosphericPressure = 101325;

    private ProjectReader(string directory) => _files = new ProjectFiles(directory, _issues);

    public static ProjectCheckResult Read(string directory)
    {
        if (!Directory.Exists(directory))
            return new ProjectCheckResult(null,
                [new ProjectIssue(IssueSeverity.Error, $"папка «{directory}» не найдена")]);
        try
        {
            return new ProjectReader(directory).Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ProjectCheckResult(null,
                [new ProjectIssue(IssueSeverity.Error, $"папка «{directory}» не читается: {error.Message}")]);
        }
    }

    private ProjectCheckResult Read()
    {
        ReadScheme();
        var oils = ReadOils();
        var sensors = _files.Exists(Sensors) ? ReadSensors() : [];
        var regimes = ReadRegimes();
        if (_files.Exists(Additives))
            _issues.Add(new ProjectIssue(IssueSeverity.Warning, "присадка в расчёте не учтена", null, Additives));

        var description = new PipelineDescription(_nodes, _pipes, _equipment, oils, sensors, _atmosphericPressure);
        foreach (var (issue, source) in DescriptionValidator.Validate(description, regimes, _gaps))
            _issues.Add(_places.TryGetValue(source, out var place)
                ? issue with { File = place.File, Line = place.Line }
                : issue);

        return _issues.Any(issue => issue.Severity == IssueSeverity.Error)
            ? new ProjectCheckResult(null, _issues)
            : new ProjectCheckResult(PipelineProject.FromChecked(description, regimes, _issues), _issues);
    }

    private void ReadScheme()
    {
        _places[new IssueSource(SourceKind.Scheme)] = (Scheme, 1);
        if (ReadRoot(Scheme) is not { } root)
        {
            _gaps.Nodes = _gaps.Arcs = true;
            return;
        }

        _atmosphericPressure = root.Quantity("атмосферное давление", Dimension.Pressure, false) ?? _atmosphericPressure;
        switch (root.Item("узлы"))
        {
            case YamlList list:
                foreach (var item in list.Items)
                    if (item is YamlText { Value: var node })
                    {
                        _nodes.Add(node);
                        _places[new IssueSource(SourceKind.Node, node)] = (Scheme, item.Line);
                    }
                    else
                    {
                        root.Fail("«узлы»: ожидается список имён; имя с двоеточием или скобками возьмите в кавычки", item.Line);
                        _gaps.Nodes = true;
                    }

                break;
            case { } other:
                root.Fail("«узлы»: ожидается список имён", other.Line);
                _gaps.Nodes = true;
                break;
            default:
                _gaps.Nodes = true;
                break;
        }

        ReadArcs(root, "трубы", ReadPipe, _pipes);
        ReadArcs(root, "насосы", ReadPump, _equipment);
        ReadArcs(root, "задвижки", (name, section) => new ValveDescription(name, NodeName(section, "от"),
            NodeName(section, "до"), section.Quantity("диаметр", Dimension.Length) ?? 0,
            section.Number("сопротивление открытой", false) ?? 0.05), _equipment);
        ReadArcs(root, "обратные клапаны", (name, section) => new CheckValveDescription(name, NodeName(section, "от"),
            NodeName(section, "до"), section.Quantity("диаметр", Dimension.Length) ?? 0,
            section.Number("сопротивление") ?? 0), _equipment);
        ReadArcs(root, "сопротивления", (name, section) => new ResistanceDescription(name, NodeName(section, "от"),
            NodeName(section, "до"), section.Quantity("диаметр", Dimension.Length) ?? 0,
            section.Number("сопротивление") ?? 0), _equipment);
        root.RejectUnknownKeys();
    }

    // Values of a failed section are placeholders: the object is dropped.
    private void ReadArcs<T>(YamlSection root, string key, Func<string, YamlSection, T> read, List<T> target)
    {
        if (root.Entries(key, false) is not { } entries)
        {
            _gaps.Arcs = true;
            return;
        }

        foreach (var (name, value) in entries)
        {
            if (OpenSection(Scheme, name, value) is { } section)
            {
                var arc = read(name.Value, section);
                section.RejectUnknownKeys();
                if (!section.Failed)
                {
                    target.Add(arc);
                    _places[new IssueSource(SourceKind.Arc, name.Value)] = (Scheme, name.Line);
                    continue;
                }
            }

            _gaps.BrokenArcs.Add(name.Value);
        }
    }

    private static string NodeName(YamlSection section, string key) => section.Text(key)?.Value ?? "";

    private PipeDescription ReadPipe(string name, YamlSection section) => new(name,
        NodeName(section, "от"),
        NodeName(section, "до"),
        section.Quantity("внутренний диаметр", Dimension.Length) ?? 0,
        section.Quantity("шероховатость", Dimension.Length) ?? 0,
        ReadProfile(name, section),
        section.Quantity("шаг", Dimension.Length, false) ?? 500,
        section.Number("множитель трения", false) ?? 1);

    private IReadOnlyList<Models.Pipes.ElevationPoint> ReadProfile(string pipe, YamlSection section)
    {
        if (section.Text("профиль") is not { } reference)
            return [];
        var file = $"{Profiles}/{reference.Value}";
        if (!_files.Exists(file))
        {
            section.Fail($"профиль «{reference.Value}» не найден в папке «{Profiles}»", reference.Line);
            return [];
        }

        var points = _files.Read(file, pipe) is { } text ? ProfileReader.Read(file, text, pipe, _issues) : null;
        if (points is null)
            section.Drop();
        return points ?? [];
    }

    private static PumpDescription ReadPump(string name, YamlSection section)
    {
        var (from, to) = (NodeName(section, "от"), NodeName(section, "до"));
        var head = new List<double>();
        switch (section.Item("напор"))
        {
            case YamlList list:
                foreach (var item in list.Items)
                    if (item is YamlText text && UnitParser.TryParseNumber(text.Value, out var coefficient))
                        head.Add(coefficient);
                    else
                        section.Fail("«напор»: ожидается список чисел", item.Line);
                break;
            case { } other:
                section.Fail("«напор»: ожидается список коэффициентов [a0, a1, a2]", other.Line);
                break;
        }

        return new PumpDescription(name, from, to, head, section.Quantity("обточка", Dimension.Fraction, false) ?? 0);
    }

    private List<OilDescription> ReadOils()
    {
        var oils = new List<OilDescription>();
        if (ReadObjects(Oils) is not { } entries)
        {
            _gaps.Oils = true;
            return oils;
        }

        foreach (var (name, value) in entries)
        {
            if (OpenSection(Oils, name, value) is { } section)
            {
                var oil = new OilDescription(name.Value,
                    section.Quantity("плотность", Dimension.Density) ?? 0,
                    ReadViscosity(section),
                    section.Quantity("температура застывания", Dimension.Temperature) ?? 0,
                    section.Quantity("опорное давление", Dimension.Pressure, false) ?? 101325,
                    section.Quantity("модуль упругости", Dimension.Pressure, false),
                    section.Quantity("теплоёмкость", Dimension.HeatCapacity, false));
                section.RejectUnknownKeys();
                if (!section.Failed)
                {
                    oils.Add(oil);
                    _places[new IssueSource(SourceKind.Oil, name.Value)] = (Oils, name.Line);
                    continue;
                }
            }

            _gaps.BrokenOils.Add(name.Value);
        }

        return oils;
    }

    private static ViscosityData ReadViscosity(YamlSection section)
    {
        const string key = "вязкость";
        var none = new ViscosityData.Constant(0);
        if (section.Item(key) is not { } item)
            return none;
        if (item is YamlText)
            return new ViscosityData.Constant(section.Quantity(key, Dimension.KinematicViscosity) ?? 0);
        if (item is not YamlMap map)
        {
            section.Fail($"«{key}»: ожидается одно значение или набор «температура: вязкость»", item.Line);
            return none;
        }

        var points = new List<(double Temperature, double Value)>();
        foreach (var (temperature, value) in map.Entries)
        {
            var viscosity = 0.0;
            string? error;
            if (!UnitParser.TryParse(temperature.Value, Dimension.Temperature, out var kelvin, out error) ||
                !UnitParser.TryParse((value as YamlText)?.Value ?? "", Dimension.KinematicViscosity, out viscosity, out error))
                section.Fail($"«{key}»: {error}", temperature.Line);
            points.Add((kelvin, viscosity));
        }

        if (section.Failed)
            return none;

        points.Sort();
        if (points.Count == 3 && IsAt(points[0], 0) && IsAt(points[1], 20) && IsAt(points[2], 50))
            return new ViscosityData.Table(points[0].Value, points[1].Value, points[2].Value);
        if (points.Count != 2)
        {
            section.Fail($"«{key}»: задайте одно значение, две точки или ровно 0, 20 и 50 °C", item.Line);
            return none;
        }

        try
        {
            return ViscosityCurve.FromPoints(points[0].Temperature, points[0].Value, points[1].Temperature, points[1].Value);
        }
        catch (ArgumentException)
        {
            section.Fail($"«{key}»: температуры двух точек должны различаться, а вязкость — быть больше нуля " +
                         "и не расти с температурой", item.Line);
            return none;
        }

        static bool IsAt((double Temperature, double Value) point, double celsius) =>
            Math.Abs(point.Temperature - 273.15 - celsius) < 1e-6;
    }

    private List<SensorDescription> ReadSensors()
    {
        var sensors = new List<SensorDescription>();
        foreach (var (tag, value) in ReadObjects(Sensors) ?? [])
        {
            if (OpenSection(Sensors, tag, value) is not { } section)
                continue;
            var location = ReadLocation(section);
            var (quantity, unit, error, isRelative) = ReadMeasurement(section);
            var file = section.Text("файл", false)?.Value;
            section.RejectUnknownKeys();
            if (section.Failed)
                continue;
            sensors.Add(new SensorDescription(tag.Value, location, quantity, unit, error, isRelative, file));
            _places[new IssueSource(SourceKind.Sensor, tag.Value)] = (Sensors, tag.Line);
        }

        return sensors;
    }

    private static SensorLocation ReadLocation(YamlSection section)
    {
        var node = section.Text("узел", false);
        var pipe = section.Text("труба", false);
        var kilometre = section.Number("километр", false);
        if (node is not null && pipe is null && !section.Has("километр"))
            return new SensorLocation.AtNode(node.Value);
        if (node is null && pipe is not null && section.Has("километр"))
            return new SensorLocation.OnPipe(pipe.Value, (kilometre ?? 0) * 1000);
        section.Fail("место датчика задаётся ключом «узел» или парой «труба» и «километр»", section.Line);
        return new SensorLocation.AtNode("");
    }

    private static (SensorQuantity Quantity, string Unit, double Error, bool IsRelative) ReadMeasurement(YamlSection section)
    {
        var none = (SensorQuantity.GaugePressure, "", 0.0, false);
        var name = section.Text("величина");
        var unit = section.Text("единица");
        var error = section.Text("погрешность");
        if (name is null || unit is null || error is null)
            return none;

        var known = Quantities.FirstOrDefault(pair => YamlSection.Canonical(pair.Key) == YamlSection.Canonical(name.Value));
        if (known.Key is null)
        {
            section.Fail($"неизвестная величина «{name.Value}»; допустимы: {string.Join(", ", Quantities.Keys)}", name.Line);
            return none;
        }

        var dimension = known.Value.Dimension();
        if (!UnitParser.TryGetFactor(unit.Value, dimension, out var factor, out _))
        {
            section.Fail($"единица «{unit.Value}» не подходит для {UnitParser.Describe(dimension)}", unit.Line);
            return none;
        }

        // An absolute error is a difference, so the offset of °C does not apply.
        if (UnitParser.TryParseNumber(error.Value, out var absolute))
            return (known.Value, unit.Value, absolute * factor, false);
        if (UnitParser.TryParse(error.Value, Dimension.Fraction, out var relative, out _))
            return (known.Value, unit.Value, relative, true);
        section.Fail($"«погрешность»: «{error.Value}» — нужно число в единицах датчика или доля показания в %", error.Line);
        return none;
    }

    private List<OperatingRegime> ReadRegimes()
    {
        var regimes = new List<OperatingRegime>();
        var files = _files.List(Regimes, Extension);
        if (files.Count == 0)
            _issues.Add(new ProjectIssue(IssueSeverity.Warning, "нет ни одного режима, считать нечего", null, Regimes));

        foreach (var file in files)
        {
            var name = file[(Regimes.Length + 1)..^Extension.Length];
            if (ReadRoot(file) is not { } root)
                continue;
            _places[new IssueSource(SourceKind.Regime, name, name)] = (file, root.Line);

            var boundaries = new Dictionary<string, BoundaryCondition>();
            if (root.Entries("границы", true) is { } nodes)
            {
                foreach (var (node, value) in nodes)
                {
                    _places[new IssueSource(SourceKind.Boundary, node.Value, name)] = (file, node.Line);
                    if (OpenSection(file, node, value) is { } section && ReadBoundary(section) is { } boundary)
                        boundaries.Add(node.Value, boundary);
                    else
                        _gaps.IncompleteRegimes.Add(name);
                }
            }
            else
                _gaps.IncompleteRegimes.Add(name);

            var positions = new Dictionary<string, double>();
            foreach (var (equipment, value) in root.Entries("оборудование", false) ?? [])
            {
                _places[new IssueSource(SourceKind.Position, equipment.Value, name)] = (file, equipment.Line);
                if (ReadPosition(file, equipment, value) is { } position)
                    positions.Add(equipment.Value, position);
            }

            root.RejectUnknownKeys();
            regimes.Add(new OperatingRegime(name, boundaries, positions));
        }

        return regimes;
    }

    private BoundaryCondition? ReadBoundary(YamlSection section)
    {
        var isSupply = section.Has("подача");
        if (isSupply == section.Has("отбор"))
        {
            section.Fail("на границе нужен один из ключей «подача» и «отбор»", section.Line);
            return null;
        }

        SupplyDescription? supply = null;
        YamlText? flow;
        if (isSupply)
        {
            supply = new SupplyDescription(section.Text("подача")?.Value ?? "",
                section.Quantity("температура", Dimension.Temperature) ?? 0);
            flow = section.Text("величина", false);
        }
        else
        {
            flow = section.Text("отбор");
            if (flow is not null && YamlSection.Canonical(flow.Value) == "по давлению")
                flow = null;
        }

        var gauge = section.Quantity(GaugePressure, Dimension.Pressure, false);
        var absolute = section.Quantity(AbsolutePressure, Dimension.Pressure, false);
        var kind = section.Text("расход", false);
        section.RejectUnknownKeys();
        if (section.Failed)
            return null;

        if ((flow is null ? 0 : 1) + (gauge is null ? 0 : 1) + (absolute is null ? 0 : 1) != 1)
        {
            section.Fail($"на границе задаётся ровно одно: «{GaugePressure}», «{AbsolutePressure}» или расход " +
                         (isSupply ? "в ключе «величина»" : "в ключе «отбор»"), section.Line);
            return null;
        }

        if (flow is null)
            return new BoundaryCondition(BoundaryQuantity.AbsolutePressure,
                gauge + _atmosphericPressure ?? absolute!.Value, supply);
        return ReadFlow(section, flow, kind) is { } value ? new BoundaryCondition(value.Quantity, value.Value, supply) : null;
    }

    private static (BoundaryQuantity Quantity, double Value)? ReadFlow(YamlSection section, YamlText flow, YamlText? kind)
    {
        if (UnitParser.TryParse(flow.Value, Dimension.MassFlowRate, out var mass, out _))
            return (BoundaryQuantity.MassFlowRate, mass);
        if (!UnitParser.TryParse(flow.Value, Dimension.VolumeFlowRate, out var volume, out var error))
        {
            section.Fail($"{error}, {UnitParser.Describe(Dimension.MassFlowRate)}", flow.Line);
            return null;
        }

        switch (kind is null ? null : YamlSection.Canonical(kind.Value))
        {
            case "рабочий":
                return (BoundaryQuantity.WorkingVolumeFlowRate, volume);
            case "приведенный":
                return (BoundaryQuantity.StandardVolumeFlowRate, volume);
            default:
                section.Fail("для объёмного расхода укажите «расход: рабочий» или «расход: приведённый»",
                    (kind ?? flow).Line);
                return null;
        }
    }

    private double? ReadPosition(string file, YamlText name, YamlItem value)
    {
        var equipment = _equipment.FirstOrDefault(item => item.Name == name.Value);
        if (value is YamlText { Value: "остановлен" } && equipment is not ValveDescription)
            return 0;
        if (value is not YamlMap map)
        {
            _issues.Add(new ProjectIssue(IssueSeverity.Error, "ожидается «{ частота: … % }» или «остановлен» у насоса, " +
                "«{ открытие: … % }» у задвижки", name.Value, file, value.Line));
            return null;
        }

        // The kind of a dropped or unknown object is not known, so either key fits.
        var section = new YamlSection(map, file, name.Value, _issues);
        var key = equipment switch
        {
            PumpDescription => "частота",
            ValveDescription => "открытие",
            _ => section.Has("открытие") ? "открытие" : "частота"
        };
        var position = section.Quantity(key, Dimension.Fraction, !section.Has("частота") && !section.Has("открытие"));
        section.RejectUnknownKeys();
        return section.Failed ? null : position;
    }

    private YamlSection? ReadRoot(string file) =>
        _files.Read(file) is { } text && YamlReader.Read(file, text, _issues) is { } map
            ? new YamlSection(map, file, null, _issues)
            : null;

    private IReadOnlyList<(YamlText Key, YamlItem Value)>? ReadObjects(string file) =>
        _files.Read(file) is { } text ? YamlReader.Read(file, text, _issues)?.Entries : null;

    private YamlSection? OpenSection(string file, YamlText name, YamlItem value)
    {
        if (value is YamlMap map)
            return new YamlSection(map, file, name.Value, _issues);
        _issues.Add(new ProjectIssue(IssueSeverity.Error, "ожидаются строки вида «ключ: значение»", name.Value, file, value.Line));
        return null;
    }
}
