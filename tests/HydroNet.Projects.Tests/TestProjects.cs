using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Tests;

/// <summary>Fictional pipelines built without files.</summary>
internal static class TestProjects
{
    public const string Pipe = "НПС-1 – НПС-2", Pump = "НПС-1/МНА-1";
    public const string Inlet = "НПС-1/вход", Discharge = "НПС-1/выход", End = "НПС-2/вход";
    public const string Winter = "зимний";

    public static PipelineProject SinglePipe() => new(
        new PipelineDescription(["А", "Б"],
            [new PipeDescription("А – Б", "А", "Б", 0.1, 0, [new(0, 0), new(100, 0)])],
            [], [new OilDescription("Нефть", 850, new ViscosityData.Constant(1e-4), 260)], []),
        [new OperatingRegime("базовый", new Dictionary<string, BoundaryCondition>
        {
            ["А"] = new(BoundaryQuantity.MassFlowRate, 1, new SupplyDescription("Нефть", 293.15)),
            ["Б"] = new(BoundaryQuantity.AbsolutePressure, 1e6)
        }, new Dictionary<string, double>())]);

    public static PipelineProject Station() => new(StationDescription(), [WinterRegime()]);

    public static PipelineDescription StationDescription() => new(
        [Inlet, Discharge, End],
        [new PipeDescription(Pipe, Discharge, End, 1, 1e-4,
            [new ElevationPoint(0, 0), new ElevationPoint(60_000, 150), new ElevationPoint(100_000, 0)])],
        [new PumpDescription(Pump, Inlet, Discharge, [250, 0, -4e-6])],
        [new OilDescription("Лёгкая", 850, new ViscosityData.Table(30e-6, 12e-6, 5e-6), 263.15, BulkModulus: 1.5e9)],
        [new SensorDescription("PT-1", new SensorLocation.OnPipe(Pipe, 40_000), SensorQuantity.GaugePressure,
            "МПа", 15_000, false)]);

    public static OperatingRegime WinterRegime() => new(Winter, new Dictionary<string, BoundaryCondition>
    {
        [Inlet] = new(BoundaryQuantity.AbsolutePressure, 701_325, new SupplyDescription("Лёгкая", 293.15)),
        [End] = new(BoundaryQuantity.WorkingVolumeFlowRate, 2500 / 3600.0)
    }, new Dictionary<string, double>());

    public static OperatingRegime With(this OperatingRegime regime, string node, BoundaryCondition boundary) =>
        regime with { Boundaries = new Dictionary<string, BoundaryCondition>(regime.Boundaries) { [node] = boundary } };

    public static OperatingRegime WithPosition(this OperatingRegime regime, string equipment, double position) =>
        regime with
        {
            EquipmentPositions = new Dictionary<string, double>(regime.EquipmentPositions) { [equipment] = position }
        };
}
