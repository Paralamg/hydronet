using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Tests;

/// <summary>Fictional pipelines built without files.</summary>
internal static class TestProjects
{
    public const long Inlet = 1, Discharge = 2, Middle = 3, End = 4;
    public const long Pump = 101, FirstPipe = 102, SecondPipe = 103;
    public const long Route = 1, Light = 1, PT1 = 1;
    public const string Winter = "winter";

    public static PipelineProject SinglePipe() => new(
        new PipelineDescription([new(1, NodeType.Supply), new(2, NodeType.Offtake)],
            [new PipeDescription(1, 1, 2, 0.1, 0, 1)], [], [new ProfileDescription(1, [new(0, 0), new(100, 0)])],
            [new OilDescription(1, 850, new ViscosityData.Constant(1e-4), 260)], []),
        [new OperatingRegime("base", new Dictionary<long, BoundaryCondition>
        {
            [1] = new(BoundaryQuantity.MassFlowRate, 1, new SupplyDescription(1, 293.15)),
            [2] = new(BoundaryQuantity.AbsolutePressure, 1e6)
        }, new Dictionary<long, double>())]);

    public static PipelineProject Station() => new(StationDescription(), [WinterRegime()]);

    /// <summary>A pump and 100 km of pipe over a 150 m summit, cut at the pressure sensor.</summary>
    public static PipelineDescription StationDescription() => new(
        [new(Inlet, NodeType.Supply, "PS1 in"), new(Discharge, Name: "PS1 out"), new(Middle), new(End, NodeType.Offtake, "PS2 in")],
        [
            new PipeDescription(FirstPipe, Discharge, Middle, 1, 1e-4, Route, 0, 40_000, Name: "PS1-KM40"),
            new PipeDescription(SecondPipe, Middle, End, 1, 1e-4, Route, 40_000, 100_000, Name: "KM40-PS2")
        ],
        [new PumpDescription(Pump, Inlet, Discharge, [250, 0, -51.84], Name: "MNA-1")],
        [new ProfileDescription(Route, [new(0, 0), new(60_000, 150), new(100_000, 0)])],
        [new OilDescription(Light, 850, new ViscosityData.Table(30e-6, 12e-6, 5e-6), 263.15, BulkModulus: 1.5e9, Name: "light")],
        [new DataPointDescription(PT1, new DataPointLocation.AtNode(Middle), DataPointQuantity.GaugePressure, 15_000, false, "PT-1")]);

    public static OperatingRegime WinterRegime() => new(Winter, new Dictionary<long, BoundaryCondition>
    {
        [Inlet] = new(BoundaryQuantity.AbsolutePressure, 701_325, new SupplyDescription(Light, 293.15)),
        [End] = new(BoundaryQuantity.WorkingVolumeFlowRate, 2500 / 3600.0)
    }, new Dictionary<long, double>());

    public static OperatingRegime With(this OperatingRegime regime, long node, BoundaryCondition boundary) =>
        regime with { Boundaries = new Dictionary<long, BoundaryCondition>(regime.Boundaries) { [node] = boundary } };

    public static OperatingRegime WithPosition(this OperatingRegime regime, long arc, double position) =>
        regime with { EquipmentPositions = new Dictionary<long, double>(regime.EquipmentPositions) { [arc] = position } };

    public static PipelineDescription WithProfile(this PipelineDescription description, params ElevationPoint[] points) =>
        description with { Profiles = [new ProfileDescription(Route, points)] };

    public static PipelineDescription WithType(this PipelineDescription description, long node, NodeType type) =>
        description with { Nodes = [.. description.Nodes.Select(item => item.Id == node ? item with { Type = type } : item)] };

    public static PipelineDescription Reversed(this PipelineDescription description) => description with
    {
        Nodes = [.. description.Nodes.Reverse()], Pipes = [.. description.Pipes.Reverse()],
        Equipment = [.. description.Equipment.Reverse()], Profiles = [.. description.Profiles.Reverse()],
        Oils = [.. description.Oils.Reverse()], DataPoints = [.. description.DataPoints.Reverse()]
    };
}
