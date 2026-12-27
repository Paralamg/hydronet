using System.Text;
using System.Text.Json;
using HydroNet.Fluids.Oil;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Files;

/// <summary>Reads a project folder. The description is validated once every file is parsed and complete.</summary>
internal sealed class ProjectReader
{
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private readonly string _directory;
    private readonly CancellationToken _token;
    private readonly List<ProjectIssue> _issues = [];
    private bool _hasErrors;
    private double? _defaultMaxGap;

    // Place of the object being read.
    private string _file = "", _object = "";

    private ProjectReader(string directory, CancellationToken token) => (_directory, _token) = (directory, token);

    public static ProjectCheckResult Read(string directory, CancellationToken token) =>
        new ProjectReader(directory, token).Read();

    private ProjectCheckResult Read()
    {
        _token.ThrowIfCancellationRequested();
        if (!Directory.Exists(_directory))
            return new ProjectCheckResult(null, [new(IssueSeverity.Error, $"папка проекта «{_directory}» не найдена")]);

        string[] regimeFiles;
        try
        {
            regimeFiles = FindRegimes();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ProjectCheckResult(null, [new(IssueSeverity.Error, $"папка проекта не читается: {error.Message}")]);
        }

        var topology = Parse<TopologyDocument>(ProjectFiles.Topology);
        var models = Parse<ModelsDocument>(ProjectFiles.Models);
        var (nodes, pipes, equipment) = topology is null || models is null ? ([], [], []) : Join(topology, models);
        var profiles = ReadProfiles();
        var oils = ReadOils();
        var points = File.Exists(Path.Combine(_directory, ProjectFiles.DataPoints)) ? ReadDataPoints() : [];
        var arcs = models?.Arcs?.Where(arc => arc is { Id: not null, Type: not null }).DistinctBy(arc => arc.Id)
            .ToDictionary(arc => arc.Id!.Value);
        var names = nodes.DistinctBy(node => node.Id).ToDictionary(node => node.Id, node => node.Name);
        var regimes = regimeFiles.Select(file => ReadRegime(file, arcs ?? [], names)).OfType<OperatingRegime>().ToArray();
        if (_hasErrors)
            return new ProjectCheckResult(null, _issues);

        _token.ThrowIfCancellationRequested();
        var description = new PipelineDescription(nodes, pipes, equipment, profiles, oils, points,
            models!.AtmosphericPressure ?? 101325, _defaultMaxGap);
        _issues.AddRange(DescriptionValidator.ValidateFiles(description, regimes));
        return new ProjectCheckResult(_issues.Any(issue => issue.Severity == IssueSeverity.Error)
            ? null
            : PipelineProject.FromChecked(description, regimes, _issues), _issues);
    }

    /// <summary>Lists the regime files and warns about files that are never read: most likely their names are mistyped.</summary>
    private string[] FindRegimes()
    {
        foreach (var name in Names(_directory).Where(name => IsJson(name) && !ProjectFiles.All.Contains(name)))
            Unused(name);
        var folder = Path.Combine(_directory, ProjectFiles.RegimeFolder);
        var names = Directory.Exists(folder) ? Names(folder) : [];
        foreach (var name in names.Where(name => !IsJson(name)))
            Unused($"{ProjectFiles.RegimeFolder}/{name}");
        string[] regimes = [.. names.Where(IsJson)];
        if (regimes.Length == 0)
            _issues.Add(new(IssueSeverity.Warning, "в проекте нет режимов", null, ProjectFiles.RegimeFolder));
        return regimes;

        static string[] Names(string folder) => [.. Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path))
            .Where(name => !name.StartsWith('.')).Order(StringComparer.Ordinal)];
        static bool IsJson(string name) => name.EndsWith(ProjectFiles.Extension, StringComparison.Ordinal);
        void Unused(string file) => _issues.Add(new(IssueSeverity.Warning, "файл не используется: такого имени нет в формате проекта",
            null, file));
    }

    private T? Parse<T>(string file) where T : Document
    {
        _token.ThrowIfCancellationRequested();
        At(file, "");
        ReadOnlySpan<byte> bytes = [];
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(_directory, file));
            if (bytes.StartsWith(ByteOrderMark))
                bytes = bytes[ByteOrderMark.Length..];
            if (JsonSerializer.Deserialize<T>(bytes, ProjectJson.Options) is not { } document)
                Fail("файл пуст");
            else if (Need(document.Version, "version") != Document.CurrentVersion)
            {
                if (document.Version is { } version)
                    FailVersion(version);
            }
            else
                return document;
        }
        catch (JsonException error)
        {
            // Another version may have other fields, so an unknown field would be a misleading reason.
            if (FindVersion(bytes) is { } version and not Document.CurrentVersion)
                FailVersion(version);
            else
                Fail(Explain(error), (int?)error.LineNumber + 1);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            Fail("файл не найден");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Fail($"файл не читается: {error.Message}");
        }

        return null;
    }

    private void FailVersion(int version) =>
        Fail($"version {version} не поддерживается, требуется {Document.CurrentVersion}");

    /// <summary>Finds the version in a file that does not match the format.</summary>
    private static int? FindVersion(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isVersion = reader.ValueTextEquals("version"u8);
                reader.Read();
                if (isVersion)
                    return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version) ? version : null;
                reader.Skip();
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Broken before the version: the original error is the best explanation.
        }

        return null;
    }

    private static string Explain(JsonException error)
    {
        var place = error.Path is { Length: > 2 } path ? $" в {path[2..]}" : ""; // without "$."
        if (error.InnerException is JsonException)
            return $"ошибка в записи JSON{place}";
        if (error.Message.Contains("could not be mapped"))
            return $"неизвестное поле{place}";
        return error.Message.Contains("Duplicate property") ? $"повторяется поле{place}" : $"недопустимое значение{place}";
    }

    private (List<NodeDescription>, List<PipeDescription>, List<EquipmentDescription>) Join(TopologyDocument topology,
        ModelsDocument models)
    {
        At(ProjectFiles.Topology, "");
        var nodeIds = Need(topology.Nodes, "nodes") ?? [];
        var links = Items(topology.Arcs, "arcs");
        At(ProjectFiles.Models, "");
        var nodeModels = Index(models.Nodes ?? [], "nodes", node => node.Id, node => Label.Node(node.Id ?? 0, node.Name));
        var arcModels = Index(Items(models.Arcs, "arcs"), "arcs", arc => arc.Id, arc => Label.Arc(arc.Id ?? 0, arc.Name));

        var nodes = new List<NodeDescription>();
        foreach (var id in nodeIds)
        {
            var model = nodeModels.GetValueOrDefault(id);
            At(ProjectFiles.Models, Label.Node(id, model?.Name));
            nodes.Add(new NodeDescription(id, model is null ? NodeType.Junction : Need(model.Type, "type"), model?.Name));
        }

        var pipes = new List<PipeDescription>();
        var equipment = new List<EquipmentDescription>();
        var arcIds = new HashSet<long>();
        foreach (var link in links)
        {
            At(ProjectFiles.Topology, link.Id is { } known ? Label.Arc(known) : "arcs");
            var (id, from, to) = (Need(link.Id, "id"), Need(link.From, "from"), Need(link.To, "to"));
            if (link.Id is null)
                continue;
            arcIds.Add(id);
            if (!arcModels.TryGetValue(id, out var model))
            {
                if (!IsComplete(models.Arcs, arc => arc.Id))
                    continue;
                At(ProjectFiles.Models, Label.Arc(id));
                Fail("дуга есть в topology.json, но её модель не задана");
                continue;
            }

            At(ProjectFiles.Models, Label.Arc(id, model.Name));
            if (model.Type == ArcType.Pipe)
                pipes.Add(Pipe(model, id, from, to));
            else if (Equipment(model, id, from, to) is { } item)
                equipment.Add(item);
        }

        var nodeSet = nodeIds.ToHashSet();
        if (topology.Nodes is not null)
            foreach (var (id, model) in nodeModels.Where(pair => !nodeSet.Contains(pair.Key)))
                Orphan(Label.Node(id, model.Name));
        if (IsComplete(topology.Arcs, link => link.Id))
            foreach (var (id, model) in arcModels.Where(pair => !arcIds.Contains(pair.Key)))
                Orphan(Label.Arc(id, model.Name));
        return (nodes, pipes, equipment);

        // A missing list or id is reported already. Links to it would only repeat the error for every object.
        static bool IsComplete<T>(IReadOnlyList<T>? items, Func<T, long?> id) where T : class =>
            items is not null && items.All(item => item is not null && id(item) is not null);

        void Orphan(string name)
        {
            At(ProjectFiles.Models, name);
            Fail("модель задана, но объекта нет в topology.json");
        }
    }

    private PipeDescription Pipe(ArcEntry arc, long id, long from, long to)
    {
        OnlyFields(arc, new ArcEntry
        {
            InnerDiameter = arc.InnerDiameter, Roughness = arc.Roughness, Profile = arc.Profile, Start = arc.Start, End = arc.End,
            GridStep = arc.GridStep, FrictionMultiplier = arc.FrictionMultiplier
        });
        return new PipeDescription(id, from, to, Need(arc.InnerDiameter, "inner_diameter"), Need(arc.Roughness, "roughness"),
            Need(arc.Profile, "profile"), arc.Start, arc.End, arc.GridStep ?? 500, arc.FrictionMultiplier ?? 1, arc.Name);
    }

    private EquipmentDescription? Equipment(ArcEntry arc, long id, long from, long to)
    {
        switch (arc.Type)
        {
            case ArcType.Pump:
                OnlyFields(arc, new ArcEntry { Head = arc.Head, ImpellerReduction = arc.ImpellerReduction });
                return new PumpDescription(id, from, to, Need(arc.Head, "head") ?? [], arc.ImpellerReduction ?? 0, arc.Name);
            case ArcType.Valve:
                OnlyFields(arc, new ArcEntry { Diameter = arc.Diameter, OpenResistance = arc.OpenResistance });
                return new ValveDescription(id, from, to, Need(arc.Diameter, "diameter"), arc.OpenResistance ?? 0.05, arc.Name);
            case ArcType.CheckValve:
                OnlyFields(arc, new ArcEntry { Diameter = arc.Diameter, Resistance = arc.Resistance });
                return new CheckValveDescription(id, from, to, Need(arc.Diameter, "diameter"),
                    Need(arc.Resistance, "resistance"), arc.Name);
            case ArcType.Resistance:
                OnlyFields(arc, new ArcEntry { Diameter = arc.Diameter, Resistance = arc.Resistance });
                return new ResistanceDescription(id, from, to, Need(arc.Diameter, "diameter"),
                    Need(arc.Resistance, "resistance"), arc.Name);
            default:
                Need(arc.Type, "type");
                return null;
        }
    }

    /// <summary>Rejects fields that the type does not have.</summary>
    /// <param name="entry">The entry as read.</param>
    /// <param name="allowed">An entry with the fields of the type only.</param>
    private void OnlyFields(ArcEntry entry, ArcEntry allowed) =>
        OnlyFields(entry, allowed with { Id = entry.Id, Type = entry.Type, Name = entry.Name }, entry.Type);

    private void OnlyFields<T>(T entry, T allowed, object? type) where T : class
    {
        if (entry.Equals(allowed))
            return;
        var extra = Fields(entry).Except(Fields(allowed));
        Fail($"поля не относятся к типу {JsonSerializer.Serialize(type, ProjectJson.Options).Trim('"')}: {string.Join(", ", extra)}");

        static IEnumerable<string> Fields(T item) =>
            JsonSerializer.SerializeToElement(item, ProjectJson.Options).EnumerateObject().Select(field => field.Name);
    }

    private List<ProfileDescription> ReadProfiles()
    {
        var profiles = new List<ProfileDescription>();
        if (Parse<ProfilesDocument>(ProjectFiles.Profiles) is not { } document)
            return profiles;
        foreach (var profile in Items(document.Profiles, "profiles"))
        {
            At(ProjectFiles.Profiles, profile.Id is { } id ? Label.Profile(id, profile.Name) : "profiles");
            profiles.Add(new ProfileDescription(Need(profile.Id, "id"), Need(profile.Points, "points") ?? [], profile.Name));
        }

        return profiles;
    }

    private List<OilDescription> ReadOils()
    {
        var oils = new List<OilDescription>();
        if (Parse<FluidsDocument>(ProjectFiles.Fluids) is not { } document)
            return oils;
        foreach (var oil in Items(document.Oils, "oils"))
        {
            At(ProjectFiles.Fluids, oil.Id is { } id ? Label.Oil(id, oil.Name) : "oils");
            var viscosity = Need(oil.Viscosity, "viscosity") is { } entry ? Viscosity(entry) : new ViscosityData.Constant(0);
            oils.Add(new OilDescription(Need(oil.Id, "id"), Need(oil.Density, "density"), viscosity,
                Need(oil.PourPoint, "pour_point"), oil.ReferencePressure ?? 101325, oil.BulkModulus, oil.HeatCapacity, oil.Name));
        }

        return oils;
    }

    private ViscosityData Viscosity(ViscosityEntry entry)
    {
        const string prefix = "viscosity.";
        switch (Need(entry.Type, prefix + "type"))
        {
            case ViscosityType.Exponential:
                OnlyFields(entry, entry with { Values = null }, entry.Type);
                return new ViscosityData.Exponential(Need(entry.Temperature, prefix + "temperature"),
                    Need(entry.Value, prefix + "value"), Need(entry.Coefficient, prefix + "coefficient"));
            case ViscosityType.Table:
                OnlyFields(entry, new ViscosityEntry { Type = entry.Type, Values = entry.Values }, entry.Type);
                if (Need(entry.Values, prefix + "values") is [var cold, var warm, var hot])
                    return new ViscosityData.Table(cold, warm, hot);
                if (entry.Values is not null)
                    Fail("viscosity.values: требуются три значения, при 273,15, 293,15 и 323,15 К");
                break;
            case ViscosityType.Constant when entry.Type is not null:
                OnlyFields(entry, new ViscosityEntry { Type = entry.Type, Value = entry.Value }, entry.Type);
                return new ViscosityData.Constant(Need(entry.Value, prefix + "value"));
        }

        return new ViscosityData.Constant(0);
    }

    private List<DataPointDescription> ReadDataPoints()
    {
        var points = new List<DataPointDescription>();
        if (Parse<DataPointsDocument>(ProjectFiles.DataPoints) is not { } document)
            return points;
        _defaultMaxGap = document.DefaultMaxGap;
        foreach (var point in Items(document.DataPoints, "data_points"))
        {
            At(ProjectFiles.DataPoints, point.Id is { } id ? Label.DataPoint(id, point.Name) : "data_points");
            if (point.Node is null == point.Arc is null)
                Fail("требуется ровно одно из полей: node, arc");
            if (point.Quantity is { } quantity && ((DataPointQuantity)quantity).IsPosition())
            {
                if (point.Error is not null || point.RelativeError is not null)
                    Fail("у положения оборудования нет погрешности: поля error и relative_error не задаются");
            }
            else if (point.Error is null == point.RelativeError is null)
                Fail("требуется ровно одно из полей: error, relative_error");
            points.Add(new DataPointDescription(Need(point.Id, "id"),
                point.Node is { } node ? new DataPointLocation.AtNode(node) : new DataPointLocation.OnArc(point.Arc ?? 0),
                (DataPointQuantity)Need(point.Quantity, "quantity"), point.RelativeError ?? point.Error ?? 0,
                point.RelativeError is not null, point.Name, point.MaxGap, point.Min, point.Max));
        }

        return points;
    }

    private OperatingRegime? ReadRegime(string fileName, Dictionary<long, ArcEntry> arcs, Dictionary<long, string?> nodes)
    {
        var file = $"{ProjectFiles.RegimeFolder}/{fileName}";
        if (Parse<RegimeDocument>(file) is not { } document)
            return null;

        var boundaries = Index(Items(document.Nodes, "nodes"), "nodes", node => node.Id,
                node => Label.Node(node.Id ?? 0, nodes.GetValueOrDefault(node.Id ?? 0)))
            .ToDictionary(pair => pair.Key, pair =>
            {
                At(file, Label.Node(pair.Key, nodes.GetValueOrDefault(pair.Key)));
                return Boundary(pair.Value);
            });
        At(file, "");
        var positions = Index(document.Arcs ?? [], "arcs", arc => arc.Id,
                arc => Label.Arc(arc.Id ?? 0, arcs.GetValueOrDefault(arc.Id ?? 0)?.Name))
            .ToDictionary(pair => pair.Key, pair =>
            {
                var arc = arcs.GetValueOrDefault(pair.Key);
                At(file, Label.Arc(pair.Key, arc?.Name));
                return Position(pair.Value, arc?.Type);
            });
        return new OperatingRegime(fileName[..^ProjectFiles.Extension.Length].Normalize(NormalizationForm.FormC), boundaries, positions);
    }

    private BoundaryCondition Boundary(BoundaryEntry entry)
    {
        var given = new (BoundaryQuantity Quantity, double? Value)[]
        {
            (BoundaryQuantity.AbsolutePressure, entry.Pressure), (BoundaryQuantity.MassFlowRate, entry.MassFlow),
            (BoundaryQuantity.WorkingVolumeFlowRate, entry.WorkingVolumeFlow),
            (BoundaryQuantity.StandardVolumeFlowRate, entry.StandardVolumeFlow)
        }.Where(item => item.Value is not null).ToArray();
        if (given.Length != 1)
            Fail("требуется ровно одно из полей: pressure, mass_flow, working_volume_flow, standard_volume_flow");
        var supply = entry.Oil is null && entry.Temperature is null
            ? null
            : new SupplyDescription(Need(entry.Oil, "oil"), Need(entry.Temperature, "temperature"));
        return given.Length == 0
            ? new BoundaryCondition(BoundaryQuantity.MassFlowRate, 0, supply)
            : new BoundaryCondition(given[0].Quantity, given[0].Value!.Value, supply);
    }

    private double Position(PositionEntry entry, ArcType? type)
    {
        // Positions of other arcs are rejected by the validator.
        if (type == ArcType.Pump && (entry.Frequency is null || entry.Opening is not null))
            Fail("у насоса задаётся только поле frequency");
        else if (type == ArcType.Valve && (entry.Opening is null || entry.Frequency is not null))
            Fail("у задвижки задаётся только поле opening");
        return entry.Frequency ?? entry.Opening ?? 0;
    }

    private Dictionary<long, T> Index<T>(IReadOnlyList<T> items, string field, Func<T, long?> id, Func<T, string> label)
        where T : class
    {
        var (file, index) = (_file, new Dictionary<long, T>());
        foreach (var item in Items(items, field))
        {
            At(file, id(item) is null ? field : label(item));
            if (id(item) is not { } key)
                Need(id(item), "id");
            else if (!index.TryAdd(key, item))
                Fail("id повторяется");
        }

        return index;
    }

    private IReadOnlyList<T> Items<T>(IReadOnlyList<T>? items, string field) where T : class
    {
        if (Need(items, field) is not { } list)
            return [];
        if (!list.Contains(null!))
            return list;
        Fail($"в списке {field} есть null");
        return [.. list.Where(item => item is not null)];
    }

    private T Need<T>(T? value, string field) where T : struct
    {
        if (value is null)
            Fail($"не задано поле {field}");
        return value.GetValueOrDefault();
    }

    private T? Need<T>(T? value, string field) where T : class
    {
        if (value is null)
            Fail($"не задано поле {field}");
        return value;
    }

    private void At(string file, string name) => (_file, _object) = (file, name);

    private void Fail(string message, int? line = null)
    {
        _hasErrors = true;
        _issues.Add(new ProjectIssue(IssueSeverity.Error, message, _object.Length == 0 ? null : _object, _file, line));
    }
}
