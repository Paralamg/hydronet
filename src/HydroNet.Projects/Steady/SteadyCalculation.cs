using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Network;
using HydroNet.Projects.Validation;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;

namespace HydroNet.Projects.Steady;

/// <summary>Стационарный расчёт режима.</summary>
public static partial class SteadyCalculation
{
    private const double FlowAccuracy = 1e-8;
    private const int MaxRepeats = 20;

    /// <summary>Рассчитывает установившийся режим и показания датчиков.</summary>
    /// <param name="project">Проверенное описание трубопровода.</param>
    /// <param name="regime">Имя режима.</param>
    /// <param name="options">Допуски решателя.</param>
    /// <param name="token">Токен отмены.</param>
    /// <remarks>
    /// Массовый расход границы с объёмным расходом зависит от найденных давления и состава, поэтому сеть решается
    /// повторно, пока он меняется больше чем на 1e-8 своей величины, но не больше 20 раз. Для подачи берётся плотность
    /// подаваемой нефти, для отбора — плотность смеси в узле.
    /// </remarks>
    /// <exception cref="ArgumentException">Режима нет в проекте.</exception>
    /// <exception cref="SteadyCalculationException">Режим неосуществим или расчёт не сошёлся.</exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён.</exception>
    public static SteadyResult Run(PipelineProject project, string regime, StaticOptions? options = null,
        CancellationToken token = default)
    {
        Guard.IsNotNull(project);
        token.ThrowIfCancellationRequested();
        var network = PipelineNetwork.Build(project, regime);
        try
        {
            Solve(network, options, token);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new SteadyCalculationException($"Режим «{network.Regime.Name}» не рассчитан. " +
                AddNames(GuardMessage.Clean(error.Message), network), error);
        }

        return CreateResult(project, network);
    }

    private static void Solve(PipelineNetwork network, StaticOptions? options, CancellationToken token)
    {
        var solver = new StaticSolver(new GraphInitializer(network.Properties), new HydraulicSolver(),
            new TransportSolver(network.Properties));
        var volumes = network.Regime.Boundaries
            .Where(pair => pair.Value.Quantity is BoundaryQuantity.WorkingVolumeFlowRate or BoundaryQuantity.StandardVolumeFlowRate)
            .Select(pair => (Boundary: pair.Value, Model: network.Graph.GetNode(network.NodeIds[pair.Key]).Model!))
            .ToArray();

        for (var repeat = 0; repeat < MaxRepeats; repeat++)
        {
            solver.Solve(network.Graph, options, token);
            var isSettled = true;
            foreach (var (boundary, model) in volumes)
            {
                var massFlow = boundary.Value * Density(network, boundary, model);
                if (Math.Abs(massFlow - Math.Abs(model.Flow.MassFlowRate)) <= FlowAccuracy * massFlow)
                    continue;
                isSettled = false;
                if (model is ProducerModel producer)
                    producer.SetBoundary(massFlow);
                else
                    ((ConsumerModel)model).SetBoundary(massFlow);
            }

            if (isSettled)
                return;
        }

        throw new InvalidOperationException(
            $"Массовый расход границ с объёмным расходом не установился за {MaxRepeats} повторов.");
    }

    private static double Density(PipelineNetwork network, BoundaryCondition boundary, INodeModel model)
    {
        var node = model.CalcFlow;
        var (mixture, temperature) = boundary.Supply is { } supply
            ? (network.Oil(supply.Oil), supply.Temperature)
            : (node.Mixture!, node.Temperature);
        return boundary.Quantity == BoundaryQuantity.StandardVolumeFlowRate
            ? network.StandardDensity(mixture)
            : network.Properties.EvaluateDensity(mixture, node.Pressure, temperature).Value;
    }

    private static string AddNames(string message, PipelineNetwork network) =>
        Integer().Replace(message, match =>
            long.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
            network.NameOf(id) is { } name
                ? $"{match.Value} «{name}»"
                : match.Value);

    private static SteadyResult CreateResult(PipelineProject project, PipelineNetwork network)
    {
        var description = project.Description;
        return new SteadyResult(network.Regime.Name, description.AtmosphericPressure,
            [.. description.Nodes.Order(StringComparer.Ordinal).Select(name =>
            {
                var flow = network.Graph.GetNode(network.NodeIds[name]).Model!.CalcFlow;
                return new NodeState(name, flow.Pressure, flow.Temperature, flow.MassFlowRate);
            })],
            [.. description.Pipes.OrderBy(pipe => pipe.Name, StringComparer.Ordinal).Select(pipe => PipeOf(pipe, network))],
            [.. description.Equipment.Select(equipment => equipment.Name).Order(StringComparer.Ordinal).Select(name =>
            {
                var model = network.Graph.GetArc(network.ArcIds[name][0]).Model!;
                return new EquipmentState(name, model.InletFlow.MassFlowRate,
                    model.OutletFlow.Pressure - model.InletFlow.Pressure,
                    model is IClosableArc { IsClosed: true } or CheckValveModel { IsClosed: true });
            })],
            [.. description.Sensors.OrderBy(sensor => sensor.Tag, StringComparer.Ordinal).Select(sensor =>
                new SensorValue(sensor.Tag, sensor.Quantity,
                    Measure(sensor.Quantity, FlowAt(sensor, network), description.AtmosphericPressure)))],
            ["теплообмен с грунтом не учтён, температура вдоль труб не меняется",
                .. project.Warnings.Select(warning => (warning with { File = null }).ToString())]);
    }

    private static PipeState PipeOf(PipeDescription pipe, PipelineNetwork network)
    {
        var sections = network.ArcIds[pipe.Name].Select(id => (PipeModel)network.Graph.GetArc(id).Model!).ToArray();
        var (inlet, outlet) = (sections[0].InletFlow, sections[^1].OutletFlow);
        var (minPressure, minPosition) = (double.PositiveInfinity, 0.0);
        var start = pipe.Profile[0].Coordinate;
        foreach (var section in sections)
        {
            var (coordinates, pressures) = (section.ProfileCoordinates, section.Pressures);
            for (var i = 0; i < pressures.Count; i++)
                if (pressures[i] < minPressure)
                    (minPressure, minPosition) = (pressures[i], start + coordinates[i]);
            start += coordinates[^1];
        }

        return new PipeState(pipe.Name, inlet.MassFlowRate, inlet.MassFlowRate / inlet.DensityAt(inlet.Pressure).Value,
            inlet.Pressure, outlet.Pressure, minPressure, minPosition);
    }

    /// <summary>State at a sensor: inside a pipe the oil and the signed flow of the pipe, at a node its mixture and throughput.</summary>
    private static Flow FlowAt(SensorDescription sensor, PipelineNetwork network)
    {
        var nodeId = network.SensorNodeIds[sensor.Tag];
        if (sensor.Location is SensorLocation.OnPipe { Pipe: var pipe })
        {
            var sections = network.ArcIds[pipe].Select(id => network.Graph.GetArc(id)).ToArray();
            return sections.FirstOrDefault(section => section.End.Id == nodeId) is { } before
                ? before.Model!.OutletFlow
                : sections[0].Model!.InletFlow;
        }

        var node = network.Graph.GetNode(nodeId).Model!.CalcFlow;
        var throughput = Math.Max(node.MassFlowRate, 0);
        foreach (var arc in network.Graph.GetIncomingArcs(nodeId))
            throughput += Math.Max(arc.Model!.OutletFlow.MassFlowRate, 0);
        foreach (var arc in network.Graph.GetOutgoingArcs(nodeId))
            throughput += Math.Max(-arc.Model!.InletFlow.MassFlowRate, 0);
        return node with { MassFlowRate = throughput };
    }

    private static double Measure(SensorQuantity quantity, Flow flow, double atmosphericPressure) => quantity switch
    {
        SensorQuantity.GaugePressure => flow.Pressure - atmosphericPressure,
        SensorQuantity.AbsolutePressure => flow.Pressure,
        SensorQuantity.MassFlowRate => flow.MassFlowRate,
        SensorQuantity.WorkingVolumeFlowRate => flow.MassFlowRate / flow.State.Density,
        SensorQuantity.StandardVolumeFlowRate => flow.MassFlowRate / flow.State.StandardDensity,
        SensorQuantity.Temperature => flow.Temperature,
        SensorQuantity.Density => flow.State.Density,
        SensorQuantity.KinematicViscosity => flow.State.KinematicViscosity,
        _ => throw new ArgumentOutOfRangeException(nameof(quantity))
    };

    // Whole numbers only: a part of a decimal fraction is not an id.
    [GeneratedRegex(@"(?<![\d.,])\d+(?!\d|[.,]\d)")]
    private static partial Regex Integer();
}
