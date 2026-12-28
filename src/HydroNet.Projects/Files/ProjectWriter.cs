using System.Text.Json;
using HydroNet.Fluids.Oil;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Files;

/// <summary>Writes a project folder. Objects go in order of ids and defaults are left out.</summary>
internal static class ProjectWriter
{
    // The same set on every system, so that a project written on macOS opens on Windows.
    private static readonly char[] ForbiddenInNames = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public static void Write(PipelineProject project, string directory)
    {
        foreach (var name in project.Regimes.Select(regime => regime.Name))
            if (name.IndexOfAny(ForbiddenInNames) >= 0 || name.Any(char.IsControl) || name.StartsWith('.') || name != name.Trim())
                throw new ArgumentException($"Имя режима «{name}» нельзя использовать как имя файла.");
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException($"Папка «{directory}» не пуста.");

        var isNew = !Directory.Exists(directory);
        // Files appear in the project folder only after all of them are written.
        var staging = Path.Combine(directory, $".saving-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, ProjectFiles.RegimeFolder));
            WriteFiles(project, staging);
            Directory.Move(Path.Combine(staging, ProjectFiles.RegimeFolder), Path.Combine(directory, ProjectFiles.RegimeFolder));
            foreach (var file in ProjectFiles.All)
                File.Move(Path.Combine(staging, file), Path.Combine(directory, file));
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            if (isNew && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
    }

    private static void WriteFiles(PipelineProject project, string directory)
    {
        var description = project.Description;
        Save(ProjectFiles.Topology, new TopologyDocument
        {
            Version = Document.CurrentVersion,
            Nodes = [.. description.Nodes.Select(node => node.Id).Order()],
            Arcs = [.. description.Pipes.Select(pipe => new ArcLink(pipe.Id, pipe.From, pipe.To))
                .Concat(description.Equipment.Select(item => new ArcLink(item.Id, item.From, item.To)))
                .OrderBy(arc => arc.Id)]
        });
        Save(ProjectFiles.Models, new ModelsDocument
        {
            Version = Document.CurrentVersion,
            AtmosphericPressure = description.AtmosphericPressure,
            Nodes = [.. description.Nodes.Where(node => node.Type != NodeType.Junction || node.Name is not null)
                .OrderBy(node => node.Id)
                .Select(node => new NodeEntry { Id = node.Id, Type = node.Type, Name = node.Name })],
            Arcs = [.. description.Pipes.Select(PipeEntry).Concat(description.Equipment.Select(EquipmentEntry)).OrderBy(arc => arc.Id)]
        });
        Save(ProjectFiles.Profiles, new ProfilesDocument
        {
            Version = Document.CurrentVersion,
            Profiles = [.. description.Profiles.OrderBy(profile => profile.Id)
                .Select(profile => new ProfileEntry { Id = profile.Id, Name = profile.Name, Points = profile.Points })]
        });
        Save(ProjectFiles.Fluids, new FluidsDocument
        {
            Version = Document.CurrentVersion, Oils = [.. description.Oils.OrderBy(oil => oil.Id).Select(OilEntry)]
        });
        Save(ProjectFiles.DataPoints, new DataPointsDocument
        {
            Version = Document.CurrentVersion,
            DefaultMaxGap = description.DefaultMaxGap,
            DataPoints = [.. description.DataPoints.OrderBy(point => point.Id).Select(PointEntry)]
        });
        foreach (var regime in project.Regimes)
            Save(ProjectFiles.Regime(regime.Name), RegimeDocument(regime, description));

        void Save<T>(string file, T document)
        {
            using var stream = new FileStream(Path.Combine(directory, file), FileMode.CreateNew);
            JsonSerializer.Serialize(stream, document, ProjectJson.Options);
            stream.WriteByte((byte)'\n');
        }
    }

    private static ArcEntry PipeEntry(PipeDescription pipe) => new()
    {
        Id = pipe.Id, Type = ArcType.Pipe, Name = pipe.Name, InnerDiameter = pipe.InnerDiameter, Roughness = pipe.Roughness,
        Profile = pipe.Profile, Start = pipe.Start, End = pipe.End, GridStep = pipe.GridStep,
        FrictionMultiplier = pipe.FrictionMultiplier
    };

    private static ArcEntry EquipmentEntry(EquipmentDescription equipment)
    {
        var entry = new ArcEntry { Id = equipment.Id, Name = equipment.Name };
        return equipment switch
        {
            PumpDescription pump => entry with
            {
                Type = ArcType.Pump, Head = pump.Head, ImpellerReduction = pump.ImpellerReduction
            },
            ValveDescription valve => entry with
            {
                Type = ArcType.Valve, Diameter = valve.Diameter, OpenResistance = valve.OpenResistance
            },
            CheckValveDescription valve => entry with
            {
                Type = ArcType.CheckValve, Diameter = valve.Diameter, Resistance = valve.Resistance
            },
            ResistanceDescription resistance => entry with
            {
                Type = ArcType.Resistance, Diameter = resistance.Diameter, Resistance = resistance.Resistance
            },
            _ => throw new NotSupportedException($"Вид оборудования {equipment.GetType().Name} не поддерживается.")
        };
    }

    private static OilEntry OilEntry(OilDescription oil) => new()
    {
        Id = oil.Id, Name = oil.Name, Density = oil.Density, ReferencePressure = oil.ReferencePressure,
        BulkModulus = oil.BulkModulus, HeatCapacity = oil.HeatCapacity, PourPoint = oil.PourPoint,
        Viscosity = oil.Viscosity switch
        {
            ViscosityData.Constant data => new ViscosityEntry { Type = ViscosityType.Constant, Value = data.Nu },
            ViscosityData.Exponential data => new ViscosityEntry
            {
                Type = ViscosityType.Exponential, Temperature = data.T0, Value = data.Nu0, Coefficient = data.K
            },
            ViscosityData.Table data => new ViscosityEntry { Type = ViscosityType.Table, Values = [data.Nu0, data.Nu20, data.Nu50] },
            _ => throw new NotSupportedException($"Данные вязкости {oil.Viscosity.GetType().Name} не поддерживаются.")
        }
    };

    private static DataPointEntry PointEntry(DataPointDescription point) => new()
    {
        Id = point.Id, Name = point.Name, Quantity = (QuantityType)point.Quantity,
        Node = (point.Location as DataPointLocation.AtNode)?.Node, Arc = (point.Location as DataPointLocation.OnArc)?.Arc,
        Error = point.IsErrorRelative || point.Quantity.IsPosition() ? null : point.Error,
        RelativeError = point.IsErrorRelative ? point.Error : null, MaxGap = point.MaxGap, Min = point.Min, Max = point.Max
    };

    private static RegimeDocument RegimeDocument(OperatingRegime regime, PipelineDescription description)
    {
        var pumps = description.Equipment.OfType<PumpDescription>().Select(pump => pump.Id).ToHashSet();
        return new RegimeDocument
        {
            Version = Document.CurrentVersion,
            Nodes = [.. regime.Boundaries.OrderBy(pair => pair.Key).Select(pair => BoundaryEntry(pair.Key, pair.Value))],
            Arcs = [.. regime.EquipmentPositions.OrderBy(pair => pair.Key).Select(pair => pumps.Contains(pair.Key)
                ? new PositionEntry { Id = pair.Key, Frequency = pair.Value }
                : new PositionEntry { Id = pair.Key, Opening = pair.Value })]
        };
    }

    private static BoundaryEntry BoundaryEntry(long id, BoundaryCondition boundary)
    {
        return new BoundaryEntry
        {
            Id = id, Pressure = If(BoundaryQuantity.AbsolutePressure), MassFlow = If(BoundaryQuantity.MassFlowRate),
            WorkingVolumeFlow = If(BoundaryQuantity.WorkingVolumeFlowRate),
            StandardVolumeFlow = If(BoundaryQuantity.StandardVolumeFlowRate),
            Oil = boundary.Supply?.Oil, Temperature = boundary.Supply?.Temperature
        };

        double? If(BoundaryQuantity quantity) => boundary.Quantity == quantity ? boundary.Value : null;
    }
}
