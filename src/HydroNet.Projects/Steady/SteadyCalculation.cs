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
    private const double Gravity = 9.81; // the value used by the pipe law

    // Residual flows of the solver are far below this value.
    private const double MinReverseFlow = 1e-3;

    /// <summary>Рассчитывает установившийся режим и показания датчиков.</summary>
    /// <param name="project">Проверенное описание трубопровода.</param>
    /// <param name="regime">Имя режима.</param>
    /// <param name="options">Допуски решателя.</param>
    /// <param name="token">Токен отмены.</param>
    /// <remarks>
    /// Массовый расход границы с объёмным расходом зависит от найденных давления и состава, поэтому сеть решается
    /// повторно, пока он меняется больше чем на 1e-8 своей величины, но не больше 20 раз. Для подачи берётся плотность
    /// подаваемой нефти, для отбора — плотность смеси в узле.
    /// Режим, в котором узел отбора подаёт нефть в сеть или работающий насос пропускает её назад, считается
    /// неосуществимым: состав такой нефти не задан, а обратного хода модель насоса не описывает.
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

        var result = CreateResult(project, network);
        RejectImpossibleFlows(result, project.Description, network.Regime);
        return result;
    }

    private static void RejectImpossibleFlows(SteadyResult result, PipelineDescription description, OperatingRegime regime)
    {
        var problems = result.Nodes
            .Where(node => node.ExternalMassFlowRate > MinReverseFlow && regime.Boundaries[node.Name].Supply is null)
            .Select(node => $"узел «{node.Name}» задан как отбор, но при таком давлении подаёт в сеть " +
                            $"{TonnesPerHour(node.ExternalMassFlowRate)} т/ч")
            .Concat(result.Equipment
                .Where(equipment => equipment.MassFlowRate < -MinReverseFlow &&
                                    description.Equipment.Any(item => item is PumpDescription && item.Name == equipment.Name))
                .Select(pump => $"через работающий насос «{pump.Name}» идёт обратный поток " +
                                $"{TonnesPerHour(-pump.MassFlowRate)} т/ч"))
            .ToArray();
        if (problems.Length > 0)
            throw new SteadyCalculationException($"Режим «{regime.Name}» неосуществим: {string.Join("; ", problems)}.");
    }

    private static string TonnesPerHour(double massFlowRate) =>
        (massFlowRate * 3.6).ToString("0.###", CultureInfo.InvariantCulture);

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
                .. ReceivingSupplies(network), .. project.Warnings.Select(warning => (warning with { File = null }).ToString())]);
    }

    private static IEnumerable<string> ReceivingSupplies(PipelineNetwork network) =>
        network.Regime.Boundaries
            .Where(pair => pair.Value.Supply is not null)
            .Select(pair => (Name: pair.Key, Flow: network.Graph.GetNode(network.NodeIds[pair.Key]).Model!.CalcFlow.MassFlowRate))
            .Where(supply => supply.Flow < -MinReverseFlow)
            .OrderBy(supply => supply.Name, StringComparer.Ordinal)
            .Select(supply => $"узел «{supply.Name}» задан как подача, но принимает из сети {TonnesPerHour(-supply.Flow)} т/ч");

    private static PipeState PipeOf(PipeDescription pipe, PipelineNetwork network)
    {
        var sections = network.ArcIds[pipe.Name].Select(id => (PipeModel)network.Graph.GetArc(id).Model!).ToArray();
        var (inlet, outlet) = (sections[0].InletFlow, sections[^1].OutletFlow);
        var (minPressure, minPosition) = (double.PositiveInfinity, 0.0);
        var start = pipe.Profile[0].Coordinate;
        var next = 0;
        foreach (var section in sections)
        {
            var (coordinates, pressures, heights) = (section.ProfileCoordinates, section.Pressures, section.Heights);
            for (var i = 0; i < pressures.Count; i++)
            {
                Consider(pressures[i], start + coordinates[i]);
                if (i + 1 == pressures.Count)
                    break;

                // The solver samples heights at grid points only. Between them the friction loss is linear, so the
                // pressure at a skipped profile point follows from its height.
                var (left, right) = (start + coordinates[i], start + coordinates[i + 1]);
                while (next < pipe.Profile.Count && pipe.Profile[next].Coordinate <= left)
                    next++;
                for (; next < pipe.Profile.Count && pipe.Profile[next].Coordinate < right; next++)
                {
                    var (position, height) = pipe.Profile[next];
                    var share = (position - left) / (right - left);
                    var density = section.InletFlow.DensityAt((pressures[i] + pressures[i + 1]) / 2).Value;
                    var gridHeight = heights[i] + share * (heights[i + 1] - heights[i]);
                    Consider(pressures[i] + share * (pressures[i + 1] - pressures[i]) + density * Gravity * (gridHeight - height),
                        position);
                }
            }

            start += coordinates[^1];
        }

        if (minPressure <= 0)
            throw new SteadyCalculationException($"Режим «{network.Regime.Name}» неосуществим: в трубе «{pipe.Name}» на километре " +
                $"{(minPosition / 1000).ToString("0.###", CultureInfo.InvariantCulture)} абсолютное давление не больше нуля.");

        return new PipeState(pipe.Name, inlet.MassFlowRate, inlet.MassFlowRate / inlet.DensityAt(inlet.Pressure).Value,
            inlet.Pressure, outlet.Pressure, minPressure, minPosition);

        void Consider(double pressure, double position)
        {
            if (pressure < minPressure)
                (minPressure, minPosition) = (pressure, position);
        }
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
